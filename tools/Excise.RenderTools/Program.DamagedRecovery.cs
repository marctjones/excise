using System.CommandLine;
using System.Diagnostics;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Rendering;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using SkiaSharp;

namespace Excise.RenderTools;

// bench/run-damaged-recovery-bench.sh drives this verb, one process per file, so a hang or
// crash in excise costs one row (the script's timeout records it) and never the whole run (#2194).
partial class Program
{
    private const string DamagedRecoveryHeader =
        "file\tbytes\tpages_considered"
        + "\texcise_status\texcise_pages\texcise_text\texcise_ink\texcise_pages_inked"
        + "\tmutool_pages\tmutool_text\tmutool_ink\tmutool_pages_inked"
        + "\tcairo_pages\tcairo_text\tcairo_ink\tcairo_pages_inked"
        + "\tpdfium_pages\tpdfium_ink\tpdfium_pages_inked"
        + "\tqpdf_status\tqpdf_pages";

    /// <summary>
    /// <c>damaged-recovery --pdf X</c>: how much content each reader recovers from one file.
    /// Prints one TSV row (<c>--header</c> prints the column names instead).
    /// Ink is the sum over the measured pages of the fraction of inked pixels, in
    /// parts per million; text is the count of non-whitespace characters.
    /// </summary>
    static Command CreateDamagedRecoveryCommand()
    {
        var pdfOption = new Option<FileInfo?>("--pdf") { Description = "Damaged PDF" };
        var maxPagesOption = new Option<int>("--max-pages") { DefaultValueFactory = _ => 3 };
        var dpiOption = new Option<int>("--dpi") { DefaultValueFactory = _ => 50 };
        var timeoutOption = new Option<int>("--timeout-ms") { DefaultValueFactory = _ => 30_000 };
        var headerOption = new Option<bool>("--header") { Description = "Print the TSV header and exit" };
        var command = new Command("damaged-recovery", "Recovered content per reader for one damaged PDF (#2194)")
        {
            pdfOption, maxPagesOption, dpiOption, timeoutOption, headerOption,
        };
        command.SetAction(parse =>
        {
            if (parse.GetValue(headerOption))
            {
                Console.WriteLine(DamagedRecoveryHeader);
                return;
            }
            var pdf = parse.GetValue(pdfOption);
            if (pdf == null)
            {
                Console.Error.WriteLine("damaged-recovery: --pdf is required");
                Environment.ExitCode = 2;
                return;
            }
            Console.WriteLine(MeasureDamagedRecovery(
                pdf.FullName, parse.GetValue(maxPagesOption), parse.GetValue(dpiOption), parse.GetValue(timeoutOption)));
        });
        return command;
    }

    private static string MeasureDamagedRecovery(string path, int maxPages, int dpi, int timeoutMs)
    {
        var name = Path.GetFileName(path);
        var bytes = new FileInfo(path).Length;

        // Excise first, in this process.
        string exciseStatus = "OK";
        int excisePages = 0;
        long exciseText = 0, exciseInk = 0;
        int exciseInked = 0;
        PdfDocument? doc = null;
        try
        {
            doc = PdfDocument.Open(path);
            excisePages = doc.PageCount;
            // A repaired open says so (#2265); such a file is not a silent loss.
            if (doc.LoadWarnings.Count > 0)
                exciseStatus = "REPAIRED";
        }
        catch (Exception ex)
        {
            exciseStatus = "OPEN_ERROR:" + ex.GetType().Name;
        }

        var qpdfPages = QpdfReferenceTool.IsAvailable ? QpdfReferenceTool.PageCount(path) : null;
        var qpdfCheck = QpdfReferenceTool.IsAvailable ? QpdfReferenceTool.Check(path) : null;
        var qpdfStatus = qpdfCheck is null ? "UNAVAILABLE" : qpdfCheck.Value.Success ? "OK" : "ERRORS";

        // Measure up to maxPages of whatever the largest claimed page count is, so a reader
        // that sees fewer pages is scored against the ones another reader found.
        var considered = Math.Min(maxPages, Math.Max(1, Math.Max(excisePages, qpdfPages ?? 0)));

        if (doc != null)
        {
            var renderer = new SkiaRenderer();
            var statuses = new List<string>();
            for (var p = 1; p <= Math.Min(considered, excisePages); p++)
            {
                try
                {
                    exciseText += CountNonSpace(new TextExtractor(doc.GetPage(p)).ExtractText());
                }
                catch (Exception ex) { statuses.Add($"TEXT_ERROR:{ex.GetType().Name}"); }
                try
                {
                    using var bmp = renderer.RenderPage(doc.GetPage(p), new RenderOptions { Dpi = dpi });
                    var ink = InkPpm(bmp);
                    exciseInk += ink;
                    if (ink > 0) exciseInked++;
                }
                catch (Exception ex) { statuses.Add($"RENDER_ERROR:{ex.GetType().Name}"); }
            }
            if (statuses.Count > 0) exciseStatus = string.Join("|", statuses.Distinct());
            doc.Dispose();
        }

        var (mPages, mInk, mInked) = RenderRef(considered, p => MutoolReferenceRenderer.RenderPage(path, p, dpi, timeoutMs));
        var (cPages, cInk, cInked) = RenderRef(considered, p => PdftocairoReferenceRenderer.RenderPage(path, p, dpi, timeoutMs));
        var (fPages, fInk, fInked) = RenderRef(considered, p => PdfiumNativeReferenceRenderer.TryRenderPage(path, p, dpi).Bitmap);

        long mText = SumText(MutoolTextExtractor.ExtractAllPages(path, considered, timeoutMs));
        long cText = SumText(PdftotextTextExtractor.ExtractAllPages(path, considered, timeoutMs));

        return string.Join('\t', name, bytes, considered,
            exciseStatus, excisePages, exciseText, exciseInk, exciseInked,
            mPages, mText, mInk, mInked,
            cPages, cText, cInk, cInked,
            fPages, fInk, fInked,
            qpdfStatus, qpdfPages?.ToString() ?? "NA");
    }

    private static (int pages, long ink, int inked) RenderRef(int considered, Func<int, SKBitmap?> render)
    {
        int pages = 0, inked = 0;
        long ink = 0;
        for (var p = 1; p <= considered; p++)
        {
            SKBitmap? bmp = null;
            try { bmp = render(p); }
            catch (Exception) { /* a reference failing is a zero, like a missing page */ }
            if (bmp == null) continue;
            using (bmp)
            {
                pages++;
                var v = InkPpm(bmp);
                ink += v;
                if (v > 0) inked++;
            }
        }
        return (pages, ink, inked);
    }

    private static long SumText(string[]? pages) => pages == null ? 0 : pages.Sum(CountNonSpace);

    private static long CountNonSpace(string? s) => s == null ? 0 : s.Count(c => !char.IsWhiteSpace(c));

    /// <summary>Inked pixels per million, same ink test as the ink-locality grid.</summary>
    private static long InkPpm(SKBitmap bmp)
    {
        long total = (long)bmp.Width * bmp.Height, ink = 0;
        if (total == 0) return 0;
        for (var y = 0; y < bmp.Height; y++)
            for (var x = 0; x < bmp.Width; x++)
                if (IsInkPixel(bmp.GetPixel(x, y))) ink++;
        return ink * 1_000_000 / total;
    }
}
