using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Markshot.Services;

static class OcrTranslationLayoutTest
{
    public static void Run()
    {
        OcrTextBlock Block(string text, int x, int y) => new(text, new Int32Rect(x, y, 48, 20));
        var document = OcrLayout.Analyze(new[]
        {
            Block("商品", 10, 10), Block("数量", 160, 10), Block("备注", 310, 10),
            Block("纸张", 10, 42), Block("已送达", 310, 42),
            Block("9", 160, 74), Block("未到货", 310, 74),
            Block("铅笔", 10, 106), Block("7", 160, 106)
        });
        Check(document.Tables.Count == 1 && document.Tables[0].ColumnCount == 3, "fixture has a table with empty cells");

        var translations = new Dictionary<string, string>
        {
            ["应用说明"] = "App guide", ["功能概览"] = "Overview", ["保留目录"] = "Keep the contents",
            ["校对原文"] = "Proofread the source", ["复核完成"] = "Finish reviewing", ["商品"] = "Item",
            ["数量"] = "Count", ["备注"] = "Notes", ["纸张"] = "Paper", ["已送达"] = "Delivered",
            ["未到货"] = "Not arrived", ["铅笔"] = "Pencils"
        };
        var provider = new FakeProvider(source => translations[source]);
        var text = "  应用说明\r\n功能概览\n\n  • 保留目录\r    2.校对原文\n    （三）复核完成\r\n\r\n" + document.Text;
        var result = Translate(provider, text);
        Check(result == Lines("  App guide", "Overview", "", "  • Keep the contents", "    2.Proofread the source",
                "    （三）Finish reviewing", "", "Item\tCount\tNotes", "Paper\t\tDelivered", "\t9\tNot arrived", "Pencils\t7\t"),
            "mixed line endings, paragraphs, list markers, indents and all table cells survive in plain text");
        Check(provider.Batched.SequenceEqual(translations.Keys) && provider.Singles.Count == 0,
            "only the translatable text of each line or cell is sent, in order");

        provider = new FakeProvider(source => "unexpected", _ => new[] { "\r\nOne\r\n line\t only\n", "  ", null });
        Check(Translate(provider, "左\t中\t右") == "One line only\t中\t右",
            "provider-added line and cell breaks are flattened, and missing translations keep the source");

        provider = new FakeProvider(source => "[" + source + "]", _ => new[] { "not enough items" });
        Check(Translate(provider, "text\n\ncolumn\tcell") == Lines("[text]", "", "[column]\t[cell]") &&
            provider.Singles.SequenceEqual(new[] { "text", "column", "cell" }),
            "a wrong-sized batch is retried item by item without shifting the result");

        provider = new FakeProvider(source => throw new Exception("unexpected provider call"));
        Check(Translate(provider, " \r\n\t") == "" && Translate(provider, "\t9\t") == "\t9\t",
            "whitespace-only input and non-language cells require no provider call");
        try
        {
            OcrTranslation.TranslateAsync(provider, "cancel me", "English", new CancellationToken(true)).GetAwaiter().GetResult();
            throw new Exception("canceled translation completed");
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("PASS cancellation is honored before translating");
        }

        Console.WriteLine("ALL PASS");
    }

    static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines);

    static string Translate(ITranslationProvider provider, string text) =>
        OcrTranslation.TranslateAsync(provider, text, "English", CancellationToken.None).GetAwaiter().GetResult();

    static void Check(bool pass, string message)
    {
        if (!pass) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }

    private sealed class FakeProvider(
        Func<string, string> translate, Func<IReadOnlyList<string>, IReadOnlyList<string>> batch = null) : ITranslationProvider
    {
        public List<string> Batched { get; } = new();
        public List<string> Singles { get; } = new();

        public Task<string> TranslateAsync(string text, string targetLanguage, CancellationToken cancellationToken)
        {
            if (targetLanguage != "English") throw new Exception("target was not forwarded");
            Singles.Add(text);
            return Task.FromResult(translate(text));
        }

        public Task<IReadOnlyList<string>> TranslateBatchAsync(
            IReadOnlyList<string> segments, string targetLanguage, CancellationToken cancellationToken)
        {
            if (targetLanguage != "English") throw new Exception("target was not forwarded");
            Batched.AddRange(segments);
            return Task.FromResult(batch == null ? segments.Select(translate).ToArray() : batch(segments));
        }
    }
}
