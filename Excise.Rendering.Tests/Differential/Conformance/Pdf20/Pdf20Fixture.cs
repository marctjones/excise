using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Excise.Rendering.Tests.Differential.Conformance.Pdf20;

/// <summary>
/// Writes one-page PDF 2.0 fixtures byte by byte, for the conformance suite
/// (#1709). It is deliberately not excise's writer: a fixture written by the
/// code under test could share its bugs.
///
/// <para>Object numbers are fixed so a case can refer to its own objects:
/// 1 catalog, 2 pages, 3 page, 4 the page's content stream, and 5, 6, ... the
/// case's extra objects in the order given. Binary stream data goes through
/// <see cref="HexStream"/> so the whole file stays ASCII and offsets are
/// string lengths.</para>
/// </summary>
internal static class Pdf20Fixture
{
    public const int PageSize = 200;

    /// <summary>A 200x200 page with <paramref name="content"/>, the page's
    /// <c>/Resources</c> dictionary body, and extra objects numbered from 5.</summary>
    public static byte[] Page(string content, string resources = "", params string[] objects) =>
        PageWithCatalog("", content, resources, objects);

    /// <summary>As <see cref="Page"/>, with <paramref name="catalog"/> added to
    /// the catalog dictionary (an optional-content configuration, say).</summary>
    public static byte[] PageWithCatalog(string catalog, string content, string resources, params string[] objects)
    {
        var bodies = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R {catalog}>>",
            $"<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 {PageSize} {PageSize}] >>",
            $"<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << {resources} >> >>",
            Stream("", content),
        };
        bodies.AddRange(objects);

        var sb = new StringBuilder("%PDF-2.0\n");
        var offsets = new List<int>();
        for (int i = 0; i < bodies.Count; i++)
        {
            offsets.Add(sb.Length);
            sb.Append(i + 1).Append(" 0 obj\n").Append(bodies[i]).Append("\nendobj\n");
        }
        int xref = sb.Length;
        sb.Append("xref\n0 ").Append(bodies.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10")).Append(" 00000 n \n");
        // ISO 32000-2 §7.5.5 requires /ID in a 2.0 file (#1730).
        sb.Append("trailer\n<< /Size ").Append(bodies.Count + 1)
          .Append(" /Root 1 0 R /ID [<00112233445566778899AABBCCDDEEFF> <00112233445566778899AABBCCDDEEFF>] >>\n")
          .Append("startxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    /// <summary>A stream object: <paramref name="dict"/> is the dictionary body without /Length.</summary>
    public static string Stream(string dict, string data) =>
        $"<< {dict} /Length {data.Length} >>\nstream\n{data}\nendstream";

    /// <summary>A stream whose binary data is written as ASCIIHex.</summary>
    public static string HexStream(string dict, IEnumerable<byte> data) =>
        Stream($"{dict} /Filter /ASCIIHexDecode",
               string.Concat(data.Select(b => b.ToString("X2"))) + ">");

    /// <summary>A coordinate in [0, <see cref="PageSize"/>] as an 8-bit sample
    /// under <c>/Decode [0 200 ...]</c>.</summary>
    public static byte Coord(double v) => (byte)Math.Round(v * 255.0 / PageSize);
}
