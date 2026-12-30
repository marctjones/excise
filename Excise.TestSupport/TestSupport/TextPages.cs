namespace Excise.TestSupport;

/// <summary>Pages of 12 pt Helvetica, one for each content stream, with a bookmark if asked for.</summary>
internal static class TextPages
{
    internal static byte[] Pages(string? bookmark, params string[] contents)
    {
        var bodies = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R {(bookmark == null ? "" : "/Outlines 4 0 R")} >>",
            $"<< /Type /Pages /Count {contents.Length} /Kids [{string.Join(" ", contents.Select((_, i) => $"{6 + 2 * i} 0 R"))}] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Outlines /First 5 0 R /Last 5 0 R /Count 1 >>",
            $"<< /Title ({bookmark ?? "none"}) /Parent 4 0 R /Dest [6 0 R /Fit] >>",
        };
        for (var i = 0; i < contents.Length; i++)
        {
            bodies.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents {7 + 2 * i} 0 R " +
                       "/Resources << /Font << /F1 3 0 R /F2 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >> >> >> >>");
            bodies.Add($"<< /Length {contents[i].Length} >>\nstream\n{contents[i]}\nendstream");
        }
        return RawPdf.FromObjects(bodies);
    }
}
