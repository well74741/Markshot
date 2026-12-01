using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Markshot.Core;

public sealed record QuickTrayEntry(string Path, bool Enabled = true);

internal static class QuickTray
{
    public const int Capacity = 10;

    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly char[] InvalidPathCharacters = ['\"', '<', '>', '|', '*', '?', '\0'];
    private const int IconCacheCapacity = 4 * Capacity;
    private const long IconCacheLifetimeMs = 60_000;
    private static readonly object IconCacheGate = new();
    private static readonly Dictionary<string, (ImageSource Image, long Expires)> IconCache = new(PathComparer);
    private static readonly Lazy<ImageSource> FallbackIcon = new(CreateFallbackIcon);

    public static List<QuickTrayEntry> Normalize(IEnumerable<QuickTrayEntry>? entries)
    {
        var result = new List<QuickTrayEntry>(Capacity);
        if (entries == null)
        {
            return result;
        }

        var seen = new HashSet<string>(PathComparer);
        foreach (var entry in entries)
        {
            // Saved paths stay in the tray even if a drive or share is unavailable.
            if (entry != null && NormalizePath(entry.Path) is { } path && seen.Add(path))
            {
                result.Add(entry with { Path = path });
                if (result.Count == Capacity)
                {
                    break;
                }
            }
        }

        return result;
    }

    public static IReadOnlyList<string> FromDrop(IDataObject data)
    {
        string[]? paths;
        try
        {
            paths = data.GetData(DataFormats.FileDrop, autoConvert: false) as string[];
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            return Array.Empty<string>();
        }

        if (paths == null)
        {
            return Array.Empty<string>();
        }

        var result = new List<string>(Capacity);
        var seen = new HashSet<string>(PathComparer);
        foreach (var candidate in paths)
        {
            if (NormalizePath(candidate) is { } path && seen.Add(path) && Exists(path))
            {
                result.Add(path);
                if (result.Count == Capacity)
                {
                    break;
                }
            }
        }

        return result;
    }

    public static List<QuickTrayEntry> Reorder(IReadOnlyList<QuickTrayEntry> entries, IReadOnlyList<string> paths)
    {
        var indexByPath = new Dictionary<string, int>(PathComparer);
        for (var i = 0; i < entries.Count; i++)
        {
            if (NormalizePath(entries[i]?.Path) is { } path)
            {
                indexByPath.TryAdd(path, i);
            }
        }

        var slots = new List<int>();
        var ordered = new List<QuickTrayEntry>();
        foreach (var identifier in paths)
        {
            if (NormalizePath(identifier) is { } path && indexByPath.Remove(path, out var index))
            {
                slots.Add(index);
                ordered.Add(entries[index]);
            }
        }

        // Only overwrite the slots of recognized participants; hidden/unlisted entries don't move.
        var result = entries.ToList();
        slots.Sort();
        for (var i = 0; i < slots.Count; i++)
        {
            result[slots[i]] = ordered[i];
        }

        return result;
    }

    /// <summary>False for a missing or invalid path. Shell launch failures are thrown to the caller.</summary>
    public static bool Open(string path)
    {
        if (NormalizePath(path) is not { } fullPath || !Exists(fullPath))
        {
            return false;
        }

        // A successful shell open can reuse an existing process and return no process handle.
        using var process = Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true, Verb = "open" });
        return true;
    }

    public static ImageSource? Icon(string path)
    {
        if (NormalizePath(path) is not { } fullPath)
        {
            return FallbackIcon.Value;
        }

        lock (IconCacheGate)
        {
            if (IconCache.TryGetValue(fullPath, out var cached) && cached.Expires > Environment.TickCount64)
            {
                return cached.Image;
            }
        }

        // Real-path lookup reads per-item icons (executables, shortcuts, folders with custom icons).
        // Shell lookup can block on a cold miss, so don't hold the cache lock during it.
        var image = ShellIcon(fullPath, 0, ShgfiIcon)
            ?? ShellIcon("file" + Path.GetExtension(fullPath), FileAttributeNormal, ShgfiIcon | ShgfiUseFileAttributes)
            ?? FallbackIcon.Value;
        lock (IconCacheGate)
        {
            if (IconCache.Count >= IconCacheCapacity && !IconCache.ContainsKey(fullPath))
            {
                IconCache.Remove(IconCache.MinBy(pair => pair.Value.Expires).Key);
            }

            IconCache[fullPath] = (image, Environment.TickCount64 + IconCacheLifetimeMs);
        }

        return image;
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static string? NormalizePath(string? path)
    {
        // Reject relative/drive-relative paths, protocols and Win32 device paths.
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.IndexOfAny(InvalidPathCharacters) >= 0)
        {
            return null;
        }

        try
        {
            var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return fullPath.StartsWith(@"\\.\", StringComparison.Ordinal) ? null : fullPath;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    private const uint ShgfiIcon = 0x0100;
    private const uint ShgfiUseFileAttributes = 0x0010;
    private const uint FileAttributeNormal = 0x0080;

    private static ImageSource? ShellIcon(string path, uint attributes, uint flags)
    {
        var info = default(ShellFileInfo);
        try
        {
            if (SHGetFileInfoW(path, attributes, ref info, (uint)Marshal.SizeOf<ShellFileInfo>(), flags) == IntPtr.Zero
                || info.Icon == IntPtr.Zero)
            {
                return null;
            }

            var bitmap = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is ExternalException or FileFormatException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            if (info.Icon != IntPtr.Zero)
            {
                Native.DestroyIcon(info.Icon);
            }
        }
    }

    private static ImageSource CreateFallbackIcon()
    {
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.SlateGray, null, Geometry.Parse("M 1,0 H 10 L 15,5 V 16 H 1 Z")));
        drawing.Children.Add(new GeometryDrawing(Brushes.WhiteSmoke, null, Geometry.Parse("M 10,1 L 14,5 H 10 Z M 4,8 H 12 V 9 H 4 Z M 4,11 H 12 V 12 H 4 Z")));
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string? DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string? TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr SHGetFileInfoW(string path, uint attributes, ref ShellFileInfo info, uint infoSize, uint flags);
}
