using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Markshot.Services;

/// <summary>
/// 离线翻译包: Marian (opus-mt) models in ONNX, downloaded on demand (never shipped with the app) into
/// %LOCALAPPDATA%\Markshot\translate\&lt;pack&gt;. Non-English pairs use English as the intermediate language.
/// </summary>
public static class OfflinePacks
{
    public sealed record Pack(string Id, string Repo, string Label, long ApproxBytes);
    public sealed record Step(Pack Pack, string Prefix = "");

    private static readonly Pack EnglishToChinese = new("en-zh", "Xenova/opus-mt-en-zh", "英文 → 中文", 120_000_000);
    private static readonly Pack ChineseToEnglish = new("zh-en", "Xenova/opus-mt-zh-en", "中文 → 英文", 120_000_000);
    private static readonly Pack EnglishToMulti = new("en-mul", "Xenova/opus-mt-en-mul", "英文 → 日法德西俄", 118_000_000);
    private static readonly Pack MultiToEnglish = new("mul-en", "Xenova/opus-mt-mul-en", "日法德西俄 → 英文", 118_000_000);
    private static readonly Pack KoreanToEnglish = new("ko-en", "Xenova/opus-mt-ko-en", "韩文 → 英文", 120_000_000);

    public static readonly Pack[] All = { EnglishToChinese, ChineseToEnglish, EnglishToMulti, MultiToEnglish, KoreanToEnglish };

    // https://huggingface.co/Helsinki-NLP/opus-mt-en-mul and the Xenova export's tokenizer.json.
    // The reverse model accepts these source languages without a tag; neither model supports Korean.
    private static readonly Dictionary<string, string> MultiPrefixes = new()
    {
        ["ja"] = ">>jpn<<", ["fr"] = ">>fra<<", ["de"] = ">>deu<<", ["es"] = ">>spa<<", ["ru"] = ">>rus<<"
    };

    /// <summary>What is fetched (remote path, local name).</summary>
    public static readonly (string Remote, string Local)[] Files =
    {
        ("tokenizer.json", "tokenizer.json"),
        ("onnx/encoder_model_quantized.onnx", "encoder.onnx"),
        ("onnx/decoder_model_merged_quantized.onnx", "decoder.onnx"),
    };

    /// <summary>Download sources: Hugging Face itself, or its mirror (reachable where the first is not).</summary>
    public static readonly (string Id, string Label, string Host)[] Mirrors =
    {
        ("hf-mirror", "hf-mirror.com（国内镜像）", "https://hf-mirror.com"),
        ("huggingface", "huggingface.co", "https://huggingface.co"),
    };

    /// <summary>Tests: packs somewhere else.</summary>
    public static string? RootOverride { get; set; }

    public static string Root => RootOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Markshot", "translate");

    public static string Folder(Pack pack) => Path.Combine(Root, pack.Id);

    public static Pack? Find(string id) => All.FirstOrDefault(pack => pack.Id == id);

    public static bool IsInstalled(Pack pack) => Files.All(file => File.Exists(Path.Combine(Folder(pack), file.Local)));

    public static bool AnyInstalled => All.Any(IsInstalled);

    public static long SizeOnDisk(Pack pack)
    {
        var folder = Folder(pack);
        return Directory.Exists(folder) ? new DirectoryInfo(folder).GetFiles().Sum(file => file.Length) : 0;
    }

    /// <summary>An ordered offline route, null if unsupported, empty if no translation is needed.</summary>
    public static Step[]? For(string text, string targetLanguage)
    {
        var target = LanguageCode(targetLanguage);
        if (target == null)
        {
            return null;
        }

        var source = DetectSource(text);
        if (source.Length == 0 || SameLanguage(source, target))
        {
            return Array.Empty<Step>();
        }

        var intoEnglish = source switch
        {
            "zh" => new Step(ChineseToEnglish),
            "ko" => new Step(KoreanToEnglish),
            _ when MultiPrefixes.ContainsKey(source) => new Step(MultiToEnglish),
            _ => null
        };
        var fromEnglish = target switch
        {
            "zh" => new Step(EnglishToChinese, ">>cmn_Hans<<"),
            "zh-hant" => new Step(EnglishToChinese, ">>cmn_Hant<<"),
            _ when MultiPrefixes.TryGetValue(target, out var prefix) => new Step(EnglishToMulti, prefix),
            _ => null
        };
        if ((source != "en" && intoEnglish == null) || (target != "en" && fromEnglish == null))
        {
            return null;
        }

        if (intoEnglish == null) return new[] { fromEnglish! };
        return fromEnglish == null ? new[] { intoEnglish } : new[] { intoEnglish, fromEnglish };
    }

    private static bool SameLanguage(string source, string? target) => source == target || (source == "zh" && target == "zh-hant");

    internal static bool NeedsTranslation(string text, string targetLanguage)
    {
        var source = DetectSource(text);
        return source.Length > 0 && !SameLanguage(source, LanguageCode(targetLanguage));
    }

    internal static string? LanguageCode(string language)
    {
        var tag = language.Trim().ToLowerInvariant().Replace('_', '-');
        if (tag.StartsWith("zh-hant-", StringComparison.Ordinal)) return "zh-hant";
        var name = tag.Split('-', 2)[0];
        return tag switch
        {
            "zh-hant" or "zh-tw" or "zh-hk" or "zh-mo" or "繁体中文" or "繁體中文" or "traditional chinese" => "zh-hant",
            "简体中文" or "簡體中文" or "中文" or "中文（简体）" or "汉语" or "chinese" or "simplified chinese" => "zh",
            "english" or "英文" or "英语" => "en",
            "japanese" or "日本語" or "日语" or "日文" => "ja",
            "korean" or "한국어" or "韩语" or "韩文" => "ko",
            "french" or "français" or "法语" or "法文" => "fr",
            "german" or "deutsch" or "德语" or "德文" => "de",
            "spanish" or "español" or "西班牙语" or "西语" => "es",
            "russian" or "русский" or "俄语" or "俄文" => "ru",
            _ when name is "zh" or "en" or "ja" or "ko" or "fr" or "de" or "es" or "ru" => name,
            _ => null
        };
    }

    internal static string SourceLabel(string code) => code switch
    {
        "zh" or "zh-hant" => "中文", "en" => "English", "ja" => "日本語", "ko" => "한국어",
        "fr" => "Français", "de" => "Deutsch", "es" => "Español", "ru" => "Русский",
        _ => "未识别语种"
    };

    private static readonly (string Code, string Common, string Distinctive)[] LatinClues =
    {
        ("en", "the and this that you your is are click save please settings", ""),
        ("fr", "les des une est avec vous votre vos pour dans pas cette cliquez veuillez enregistrer", "bonjour merci français réglages"),
        ("de", "das die der den und ist sind mit ich nicht sie ihre bitte speichern klicken", "hallo danke deutsch einstellungen"),
        ("es", "los las una para por con usted esta que qué está haga clic guardar cambios", "hola gracias español buenos días")
    };

    /// <summary>Offline source guess. Pure Han defaults to Chinese; ambiguous Latin defaults to English.</summary>
    internal static string DetectSource(string text)
    {
        int kana = 0, hangul = 0, han = 0, cyrillic = 0, latin = 0, letters = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (!Rune.IsLetter(rune)) continue;
            letters++;
            switch (rune.Value)
            {
                case >= 0x3040 and <= 0x30FF or >= 0xFF66 and <= 0xFF9F: kana++; break;
                case >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F or >= 0xAC00 and <= 0xD7FF: hangul++; break;
                case >= 0x3400 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF: han++; break;
                case >= 0x0400 and <= 0x052F: cyrillic++; break;
                case >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= 0x00C0 and <= 0x024F: latin++; break;
            }
        }

        if (letters == 0) return "";
        if (kana > 0 && kana * 4 >= han && (kana + han) * 3 >= letters) return "ja";
        if (hangul > 0 && hangul >= han && hangul * 3 >= letters) return "ko";
        if (han > 0 && han * 3 >= letters) return "zh";
        if (cyrillic > 0 && cyrillic * 2 >= letters) return "ru";
        if (latin == 0 || latin * 2 < letters) return "und";

        var words = Regex.Matches(text.ToLowerInvariant(), @"\p{L}+").Select(match => match.Value).ToHashSet();
        var ranked = LatinClues.Select(clue => (clue.Code, Score: clue.Common.Split(' ').Count(words.Contains) +
                2 * clue.Distinctive.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(words.Contains)))
            .OrderByDescending(clue => clue.Score).ToArray();
        return ranked[0].Score >= 2 && ranked[0].Score > ranked[1].Score ? ranked[0].Code : "en";
    }

    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Downloads a pack (each file to .part first; a stopped download leaves nothing half-done in use).</summary>
    public static async Task DownloadAsync(Pack pack, string mirrorId, IProgress<(long Done, long Total)>? progress, CancellationToken token)
    {
        await FetchAsync(pack.Repo, Files, Folder(pack), pack.ApproxBytes, mirrorId, progress, token);
        OfflineTranslator.Forget(pack.Id);
    }

    /// <summary>Files of a Hugging Face model into a folder (also used by the recognition model packs).</summary>
    internal static async Task FetchAsync(string repo, (string Remote, string Local)[] files, string folder, long total, string mirrorId,
        IProgress<(long Done, long Total)>? progress, CancellationToken token)
    {
        var host = Mirrors.FirstOrDefault(mirror => mirror.Id == mirrorId).Host ?? Mirrors[0].Host;
        Directory.CreateDirectory(folder);
        long done = 0;
        foreach (var (remote, local) in files)
        {
            var target = Path.Combine(folder, local);
            if (File.Exists(target))
            {
                done += new FileInfo(target).Length;
                continue;
            }

            var part = target + ".part";
            using var response = await Http.GetAsync($"{host}/{repo}/resolve/main/{remote}", HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = File.Create(part))
            {
                var buffer = new byte[1 << 16];
                int read;
                while ((read = await input.ReadAsync(buffer, token)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    done += read;
                    progress?.Report((done, Math.Max(total, done)));
                }
            }

            File.Move(part, target, overwrite: true);
        }

        progress?.Report((done, done));
    }

    public static void Delete(Pack pack)
    {
        OfflineTranslator.Forget(pack.Id);
        var folder = Folder(pack);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

/// <summary>One downloaded Marian pack: SentencePiece (unigram) pieces → encoder → greedy decoding with the cache.</summary>
public sealed class OfflineTranslator : IDisposable
{
    private static readonly Dictionary<string, OfflineTranslator> Loaded = new();
    private static readonly object Gate = new();

    private const int Eos = 0;
    private readonly InferenceSession _encoder;
    private readonly InferenceSession _decoder;
    private readonly Unigram _tokenizer;
    private readonly int _pad;
    private readonly object _run = new();

    private OfflineTranslator(OfflinePacks.Pack pack)
    {
        var folder = OfflinePacks.Folder(pack);
        _tokenizer = Unigram.Load(Path.Combine(folder, "tokenizer.json"));
        _pad = _tokenizer.Id("<pad>") ?? throw new InvalidDataException($"离线翻译包「{pack.Label}」缺少 <pad> 词元");
        using var options = new SessionOptions { IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) };
        _encoder = new InferenceSession(Path.Combine(folder, "encoder.onnx"), options);
        try
        {
            _decoder = new InferenceSession(Path.Combine(folder, "decoder.onnx"), options);
        }
        catch
        {
            _encoder.Dispose();
            throw;
        }
    }

    private static long _lastUse;
    private static Timer? _idle;

    public static OfflineTranslator Get(OfflinePacks.Pack pack)
    {
        lock (Gate)
        {
            // Let go after a few minutes unused; loaded again on the next translation.
            _lastUse = Environment.TickCount64;
            _idle ??= new Timer(_ =>
            {
                if (Environment.TickCount64 - _lastUse > OcrService.UnloadAfter.TotalMilliseconds)
                {
                    lock (Gate)
                    {
                        foreach (var (id, idle) in Loaded.ToList())
                        {
                            if (Monitor.TryEnter(idle._run)) // not while it translates
                            {
                                try
                                {
                                    Loaded.Remove(id);
                                    idle.Dispose();
                                }
                                finally
                                {
                                    Monitor.Exit(idle._run);
                                }
                            }
                        }
                    }
                }
            }, null, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));
            if (!Loaded.TryGetValue(pack.Id, out var translator))
            {
                Loaded[pack.Id] = translator = new OfflineTranslator(pack);
            }

            return translator;
        }
    }

    /// <summary>A pack downloaded again / removed: its sessions go.</summary>
    public static void Forget(string id)
    {
        lock (Gate)
        {
            if (Loaded.Remove(id, out var translator))
            {
                translator.Dispose();
            }
        }
    }

    public void Dispose()
    {
        _encoder.Dispose();
        _decoder.Dispose();
    }

    /// <summary>Translates line by line (each line one sentence for the model; blank lines stay).</summary>
    public string Translate(string text, string prefix, CancellationToken token)
    {
        if (prefix.Length > 0 && _tokenizer.Id(prefix) == null)
        {
            throw new InvalidDataException($"离线翻译包缺少目标语言词元 {prefix}，请删除后重新下载");
        }

        var lines = text.Replace("\r\n", "\n").Split('\n');
        var result = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            token.ThrowIfCancellationRequested();
            result.Add(string.IsNullOrWhiteSpace(line) ? line : TranslateLine(line.Trim(), prefix, token));
        }

        return string.Join(Environment.NewLine, result);
    }

    private string TranslateLine(string line, string prefix, CancellationToken token)
    {
        var ids = _tokenizer.Encode(prefix.Length > 0 ? prefix + " " + line : line);
        if (ids.Count > 500)
        {
            ids = ids.Take(500).ToList();
        }

        ids.Add(Eos);
        lock (_run)
        {
            var n = ids.Count;
            var inputIds = new DenseTensor<long>(ids.Select(id => (long)id).ToArray(), new[] { 1, n });
            var mask = new DenseTensor<long>(Enumerable.Repeat(1L, n).ToArray(), new[] { 1, n });
            using var encoded = _encoder.Run(new[]
            {
                NamedOnnxValue.CreateFromTensor("input_ids", inputIds),
                NamedOnnxValue.CreateFromTensor("attention_mask", mask)
            });
            var hidden = encoded.First().AsTensor<float>().ToDenseTensor();

            var past = new Dictionary<string, DenseTensor<float>>();
            foreach (var (name, meta) in _decoder.InputMetadata.Where(input => input.Key.StartsWith("past_key_values", StringComparison.Ordinal)))
            {
                var dims = meta.Dimensions.Select((d, i) => d > 0 ? d : i == 0 ? 1 : 0).ToArray();
                past[name] = new DenseTensor<float>(dims);
            }

            var output = new List<int>();
            var next = _pad;
            var limit = Math.Min(512, n * 3 + 10);
            for (var step = 0; step < limit; step++)
            {
                token.ThrowIfCancellationRequested();
                var inputs = new List<NamedOnnxValue>
                {
                    NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(new[] { (long)next }, new[] { 1, 1 })),
                    NamedOnnxValue.CreateFromTensor("encoder_hidden_states", hidden),
                    NamedOnnxValue.CreateFromTensor("encoder_attention_mask", mask)
                };
                if (_decoder.InputMetadata.ContainsKey("use_cache_branch"))
                {
                    inputs.Add(NamedOnnxValue.CreateFromTensor("use_cache_branch", new DenseTensor<bool>(new[] { step > 0 }, new[] { 1 })));
                }

                inputs.AddRange(past.Select(pair => NamedOnnxValue.CreateFromTensor(pair.Key, pair.Value)));
                using var results = _decoder.Run(inputs);
                var logits = results.First(result => result.Name == "logits").AsTensor<float>();
                var vocab = logits.Dimensions[2];
                var best = -1;
                var bestScore = float.NegativeInfinity;
                for (var v = 0; v < vocab; v++)
                {
                    if (v == _pad)
                    {
                        continue;
                    }

                    var score = logits[0, 0, v];
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = v;
                    }
                }

                if (best == Eos || best < 0)
                {
                    break;
                }

                output.Add(best);
                next = best;
                foreach (var result in results.Where(result => result.Name.StartsWith("present", StringComparison.Ordinal)))
                {
                    var name = "past_key_values" + result.Name["present".Length..];
                    // The encoder's part is fixed after the first step (the cached branch gives it back unchanged / empty).
                    if (step > 0 && name.EndsWith(".encoder.key", StringComparison.Ordinal) || step > 0 && name.EndsWith(".encoder.value", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    past[name] = result.AsTensor<float>().ToDenseTensor();
                }
            }

            return _tokenizer.Decode(output);
        }
    }

    /// <summary>The SentencePiece unigram model from tokenizer.json (Viterbi over its pieces; the ids are the model's).</summary>
    internal sealed class Unigram
    {
        private readonly Dictionary<string, (int Id, double Score)> _pieces = new();
        private readonly string[] _byId;
        private readonly HashSet<int> _special = new();
        private readonly int _unk;
        private readonly int _longest;

        private Unigram(List<(string Piece, double Score)> vocab, int unk, IEnumerable<int> special)
        {
            _byId = new string[vocab.Count];
            for (var i = 0; i < vocab.Count; i++)
            {
                _byId[i] = vocab[i].Piece;
                _pieces.TryAdd(vocab[i].Piece, (i, vocab[i].Score));
                _longest = Math.Max(_longest, vocab[i].Piece.Length);
            }

            _unk = unk;
            foreach (var id in special)
            {
                _special.Add(id);
            }
        }

        public static Unigram Load(string path)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            var model = doc.RootElement.GetProperty("model");
            var vocab = model.GetProperty("vocab").EnumerateArray()
                .Select(entry => (entry[0].GetString() ?? "", entry[1].GetDouble())).ToList();
            var unk = model.TryGetProperty("unk_id", out var u) && u.ValueKind == JsonValueKind.Number ? u.GetInt32() : 1;
            var special = doc.RootElement.TryGetProperty("added_tokens", out var added)
                ? added.EnumerateArray().Where(t => t.GetProperty("special").GetBoolean()).Select(t => t.GetProperty("id").GetInt32()).ToList()
                : new List<int>();
            for (var i = 0; i < vocab.Count; i++)
            {
                if (vocab[i].Item1.StartsWith(">>", StringComparison.Ordinal) && vocab[i].Item1.EndsWith("<<", StringComparison.Ordinal))
                {
                    special.Add(i); // language tags
                }
            }

            return new Unigram(vocab, unk, special);
        }

        public int? Id(string piece) => _pieces.TryGetValue(piece, out var entry) ? entry.Id : null;

        /// <summary>Words (split at white space) as ▁word, each cut into the likeliest pieces; a language tag stays whole.</summary>
        public List<int> Encode(string text)
        {
            var ids = new List<int>();
            foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (word.StartsWith(">>", StringComparison.Ordinal) && _pieces.TryGetValue(word, out var tag))
                {
                    ids.Add(tag.Id);
                    continue;
                }

                ids.AddRange(Viterbi("▁" + word));
            }

            return ids;
        }

        private IEnumerable<int> Viterbi(string text)
        {
            var n = text.Length;
            var best = new double[n + 1];
            var from = new int[n + 1];
            var piece = new int[n + 1];
            Array.Fill(best, double.NegativeInfinity);
            best[0] = 0;
            for (var end = 1; end <= n; end++)
            {
                for (var start = Math.Max(0, end - _longest); start < end; start++)
                {
                    if (double.IsNegativeInfinity(best[start]))
                    {
                        continue;
                    }

                    if (_pieces.TryGetValue(text[start..end], out var entry) && !_special.Contains(entry.Id))
                    {
                        var score = best[start] + entry.Score;
                        if (score > best[end])
                        {
                            best[end] = score;
                            from[end] = start;
                            piece[end] = entry.Id;
                        }
                    }
                }

                if (double.IsNegativeInfinity(best[end]))
                {
                    // Unknown character: one <unk> for it.
                    best[end] = best[end - 1] - 20;
                    from[end] = end - 1;
                    piece[end] = _unk;
                }
            }

            var result = new List<int>();
            for (var at = n; at > 0; at = from[at])
            {
                result.Add(piece[at]);
            }

            result.Reverse();
            return result;
        }

        public string Decode(IEnumerable<int> ids)
        {
            var text = new StringBuilder();
            foreach (var id in ids)
            {
                if (id < 0 || id >= _byId.Length || _special.Contains(id) || id == _unk)
                {
                    continue;
                }

                text.Append(_byId[id]);
            }

            var plain = text.ToString().Replace('▁', ' ').Trim();
            // No spaces next to Chinese characters / full-width punctuation (the pieces put one before each word).
            return System.Text.RegularExpressions.Regex.Replace(plain, @"\s+(?=[　-〿㐀-鿿＀-￯])|(?<=[　-〿㐀-鿿＀-￯])\s+", "");
        }
    }
}

/// <summary>Runs the downloaded offline model(s), using English when a pair needs two steps.</summary>
public sealed class OfflineProvider : ITranslationProvider
{
    public Task<string> TranslateAsync(string text, string targetLanguage, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(text) ? Task.FromResult(string.Empty) :
            Task.Run(() => Translate(text, targetLanguage, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<string>> TranslateBatchAsync(IReadOnlyList<string> segments, string targetLanguage, CancellationToken cancellationToken) =>
        segments.Count == 0 ? Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()) :
            Task.Run<IReadOnlyList<string>>(() => segments.Select(segment => Translate(segment, targetLanguage, cancellationToken)).ToArray(), cancellationToken);

    private static string Translate(string text, string targetLanguage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(text)) return text;

        var route = OfflinePacks.For(text, targetLanguage);
        if (route == null)
        {
            if (OfflinePacks.LanguageCode(targetLanguage) == "ko")
            {
                throw new InvalidOperationException("韩文离线包仅支持从韩文翻出，请选择其他目标语言，或使用大模型 API 译成韩文");
            }

            throw new InvalidOperationException("离线翻译不支持这个语言方向。支持中、英、日、法、德、西、俄语，韩语仅作原文");
        }

        var missing = route.Where(step => !OfflinePacks.IsInstalled(step.Pack)).Select(step => step.Pack.Label).Distinct().ToArray();
        if (missing.Length > 0)
        {
            var pivot = route.Length > 1 ? "此方向经英文中转。" : "";
            throw new InvalidOperationException($"{pivot}还没有下载离线翻译包「{string.Join("」「", missing)}」：设置 → 翻译 → 离线翻译包");
        }

        foreach (var step in route)
        {
            token.ThrowIfCancellationRequested();
            text = OfflineTranslator.Get(step.Pack).Translate(text, step.Prefix, token);
        }

        return text;
    }
}
