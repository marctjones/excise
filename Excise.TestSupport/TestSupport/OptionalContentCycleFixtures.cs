using System.IO;
using System.Text;

namespace Excise.TestSupport;

/// <summary>
/// Malformed optional-content graphs that name themselves (#2262). Unguarded, the
/// visibility walk recurses until the stack overflows, which .NET cannot catch.
/// Each page draws VISIBLE then SECRET (inside an <c>/OC /MC0 BDC</c> span whose
/// property object is object 6), so a test can check the cycle evaluates as
/// visible and that the text is still found and removable.
/// </summary>
internal static class OptionalContentCycleFixtures
{
    public const string Secret = "CYCLESECRET";

    /// <summary>(a) OCMD whose /VE expression names the OCMD itself.</summary>
    public static byte[] OcmdVeNamesItself() => Build(
        "<< /Type /OCMD /VE [/And 6 0 R] >>");

    /// <summary>(b) /VE nests through an indirect array that contains itself twice (exponential if unguarded).</summary>
    public static byte[] VeArrayNestsBackToItself() => Build(
        "<< /Type /OCMD /VE 7 0 R >>",
        "[/Or 7 0 R 7 0 R 6 0 R]");

    /// <summary>(c) A typeless wrapper whose /OC points at itself.</summary>
    public static byte[] OcWrapperPointsAtItself() => Build(
        "<< /OC 6 0 R >>");

    /// <summary>Two OCMDs that point at each other through /OCGs.</summary>
    public static byte[] OcmdsPointAtEachOther() => Build(
        "<< /Type /OCMD /OCGs [7 0 R] >>",
        "<< /Type /OCMD /OCGs [6 0 R] >>");

    /// <summary>
    /// A /Properties entry that is a bare name, matching a hidden OCG by /Name:
    /// the SECRET span is hidden. Both copies of the rule must agree.
    /// </summary>
    public static byte[] BareNamePropertyForHiddenLayer() => Build(
        "<< /Type /OCG /Name (Hidden) >>",
        propertyEntry: "/Hidden",
        ocProperties: "<< /OCGs [6 0 R] /D << /OFF [6 0 R] >> >>");

    private static byte[] Build(
        string object6, string? object7 = null, string? propertyEntry = null, string? ocProperties = null)
    {
        var content =
            "BT /F1 24 Tf 100 700 Td (VISIBLE) Tj ET\n" +
            "/OC /MC0 BDC\n" +
            $"BT /F1 24 Tf 100 600 Td ({Secret}) Tj ET\n" +
            "EMC";
        var length = Encoding.Latin1.GetBytes(content).Length;

        var bodies = new System.Collections.Generic.List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R" + (ocProperties != null ? $" /OCProperties {ocProperties}" : "") + " >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R " +
                $"/Resources << /Font << /F1 5 0 R >> /Properties << /MC0 {propertyEntry ?? "6 0 R"} >> >> >>",
            $"<< /Length {length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            object6,
        };
        if (object7 != null)
            bodies.Add(object7);

        using var ms = new MemoryStream();
        void Write(string value)
        {
            var bytes = Encoding.Latin1.GetBytes(value);
            ms.Write(bytes, 0, bytes.Length);
        }

        Write("%PDF-1.7\n");
        var offsets = new long[bodies.Count + 1];
        for (var i = 0; i < bodies.Count; i++)
        {
            offsets[i + 1] = ms.Position;
            Write($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }

        var xref = ms.Position;
        Write($"xref\n0 {bodies.Count + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= bodies.Count; i++)
            Write($"{offsets[i]:D10} 00000 n \n");
        Write($"trailer\n<< /Root 1 0 R /Size {bodies.Count + 1} >>\nstartxref\n{xref}\n%%EOF");
        return ms.ToArray();
    }
}
