using System.Text;

namespace Excise.TestSupport;

/// <summary>The object bodies of a small PDF, and the file made of them.</summary>
internal static class PdfPieces
{
    internal const string HelveticaFont =
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    internal static byte[] Obj(string dict) => Encoding.Latin1.GetBytes(dict);

    internal static byte[] Stream(string dictExtra, string content)
    {
        var data = Encoding.Latin1.GetBytes(content);
        var head = Encoding.Latin1.GetBytes($"<< {dictExtra} /Length {data.Length} >>\nstream\n");
        var tail = Encoding.Latin1.GetBytes("\nendstream");
        return head.Concat(data).Concat(tail).ToArray();
    }

    /// <summary>Assemble object bodies (object 1..N) into a valid PDF file.</summary>
    internal static byte[] Build(params byte[][] objects)
    {
        return RawPdf.FromObjects(objects, version: "1.4");
    }
}
