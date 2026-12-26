using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Text;
using Excise.Core.Tests.Content;

namespace Excise.Copy.Tests;

/// <summary>
/// The same copy path the app uses (<c>TextSelectionEngine</c> then
/// <c>CopiedFormatting.Build</c>), without a screen and without the computer clipboard.
/// </summary>
internal static class CopyDriver
{
    public const string Helvetica =
        "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\nendobj\n";

    public static byte[] Pdf(string content, string extraFontResources = "", string extraPageEntries = "") =>
        ContentStreamFixture.Build(content, Helvetica, extraFontResources: extraFontResources, extraPageEntries: extraPageEntries);

    public static (string Html, string Rtf, string Text, string Selected) CopyPage(byte[] pdf, int pageNumber = 1)
    {
        using var document = PdfDocument.Open(pdf);
        var page = document.GetPage(pageNumber);
        var reading = TextSelectionEngine.SortReadingOrder(page.Letters);
        if (reading.Count == 0) return ("", "", "", "");
        return CopyRange(page, reading[0], reading[^1]);
    }

    public static (string Html, string Rtf, string Text, string Selected) CopyRange(PdfPage page, Letter start, Letter end)
    {
        var reading = TextSelectionEngine.SortReadingOrder(page.Letters);
        var selection = TextSelectionEngine.BuildSelection(
            reading, page.Letters, start, end, TextSelectionEngine.EstimateColumnGap(reading));
        var (html, rtf, text) = CopiedFormatting.Build(
            [new CopiedPart(page, selection.Text, selection.TextLetters)], readLayout: true);
        return (html, rtf, text, selection.Text);
    }

    public static string Lines(params (int X, int Y, string Text)[] lines) =>
        "BT /F1 12 Tf " + string.Concat(lines.Select(l => $"1 0 0 1 {l.X} {l.Y} Tm ({Escape(l.Text)}) Tj ")) + "ET";

    private static string Escape(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal)
            .Replace(")", "\\)", StringComparison.Ordinal);
}
