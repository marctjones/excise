using System.IO;
using System.Text;

namespace Excise.TestSupport;

/// <summary>
/// A form XObject whose marked content does not balance (#1899, #2088). Viewers read it two
/// ways. ISO 32000-2 §14.6, Poppler and PDFium scope a marked-content sequence to one content
/// stream. MuPDF and Ghostscript keep one stack across every <c>Do</c>. Layer object 6 is OFF.
/// Every row is 12 pt Helvetica starting at x=100. Each <see cref="Row"/> says whether each
/// reading paints it. The extended view paints a row when either reading does.
/// </summary>
internal static class UnbalancedFormMarkedContentFixtures
{
    internal sealed record Row(string Text, double PdfY, bool PaintedPerStream, bool PaintedOneStack)
    {
        public bool PaintedByExtendedView => PaintedPerStream || PaintedOneStack;
    }

    /// <summary>
    /// The page opens a hidden span and calls a form that starts with a stray <c>EMC</c>.
    /// Under §14.6 that <c>EMC</c> is ignored. Under one stack it closes the page's span,
    /// which reveals the form's text and the page text after the <c>Do</c>.
    /// </summary>
    public static readonly Row[] StrayEmcRows =
    [
        new("HIDDENSECRET", 700, PaintedPerStream: false, PaintedOneStack: true),
        new("VISIBLE", 650, PaintedPerStream: true, PaintedOneStack: true),
        new("FORMTEXT", 600, PaintedPerStream: false, PaintedOneStack: true),
    ];

    public static byte[] StrayEmc(bool transparencyGroupForm = false) => Build(
        "/OC /MC0 BDC\n/Fx Do\nBT /F1 12 Tf 100 700 Td (HIDDENSECRET) Tj ET\nEMC\n" +
            "BT /F1 12 Tf 100 650 Td (VISIBLE) Tj ET",
        "EMC\nBT /F1 12 Tf 100 600 Td (FORMTEXT) Tj ET",
        transparencyGroupForm);

    /// <summary>
    /// The form opens a hidden span and never closes it. Under §14.6 the span ends with the
    /// form, so the page text after the <c>Do</c> paints. Under one stack it stays open and
    /// hides that text. The form's own text is hidden under both readings: it is the row
    /// that pins the extended view to "either reading", not "every layer".
    /// </summary>
    public static readonly Row[] UnclosedHiddenSpanRows =
    [
        new("PAGESECRET", 700, PaintedPerStream: true, PaintedOneStack: false),
        new("FORMJUNK", 600, PaintedPerStream: false, PaintedOneStack: false),
    ];

    public static byte[] UnclosedHiddenSpan() => Build(
        "/Fx Do\nBT /F1 12 Tf 100 700 Td (PAGESECRET) Tj ET",
        "/OC /MC0 BDC\nBT /F1 12 Tf 100 600 Td (FORMJUNK) Tj ET",
        transparencyGroupForm: false);

    /// <summary>
    /// A form that invokes itself, called inside a hidden span. The extended view walks a
    /// form met in hidden content instead of skipping it, so it must reach the form-depth
    /// guard and return rather than overflow the stack. VISIBLE (y=650) follows the span.
    /// </summary>
    public static byte[] SelfInvokingFormInHiddenContent() => Build(
        "/OC /MC0 BDC\n/Fx Do\nEMC\nBT /F1 12 Tf 100 650 Td (VISIBLE) Tj ET",
        "/Fx Do",
        transparencyGroupForm: false,
        formXObjects: "/XObject << /Fx 7 0 R >> ");

    /// <summary>
    /// Marked content that crosses a DeviceCMYK transparency group (#2267). The page group and
    /// both group forms are DeviceCMYK, so each group renders through a child context with its
    /// own bitmap. Fu leaves a hidden span open. Group Gs starts with a stray <c>EMC</c>, which
    /// under one stack closes that span. The page then opens a hidden span and calls Fe, a
    /// form holding one stray <c>EMC</c>, before AFTERGROUP: under one stack that row paints,
    /// but only if the pop inside Gs reached the page's stack. Group Gh opens a hidden span
    /// and calls Fe inside the group (the shape #2267 describes).
    /// </summary>
    public static readonly Row[] GroupCrossingRows =
    [
        new("AFTERGROUP", 700, PaintedPerStream: false, PaintedOneStack: true),
        new("GROUPTEXT", 650, PaintedPerStream: true, PaintedOneStack: true),
        new("INGROUP", 600, PaintedPerStream: false, PaintedOneStack: true),
        new("VISIBLE", 500, PaintedPerStream: true, PaintedOneStack: true),
    ];

    public static byte[] GroupCrossing()
    {
        const string group = "/Group << /S /Transparency /CS /DeviceCMYK >> ";
        const string resources = "/Resources << /Font << /F1 5 0 R >> " +
            "/XObject << /Fu 7 0 R /Gs 8 0 R /Fe 9 0 R /Gh 10 0 R >> /Properties << /MC0 6 0 R >> >> ";
        string Form(string content, bool isGroup) => Stream(content,
            "/Type /XObject /Subtype /Form /BBox [0 0 612 792] " + (isGroup ? group : "") + resources);
        return Build(
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [6 0 R] /D << /OFF [6 0 R] >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R " + group + resources + ">>",
            Stream("/Fu Do\n/Gs Do\n/OC /MC0 BDC\n/Fe Do\nBT /F1 12 Tf 100 700 Td (AFTERGROUP) Tj ET\nEMC\n" +
                "/Gh Do\nBT /F1 12 Tf 100 500 Td (VISIBLE) Tj ET"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /OCG /Name (Alpha) >>",
            Form("/OC /MC0 BDC", isGroup: false),
            Form("EMC\nBT /F1 12 Tf 100 650 Td (GROUPTEXT) Tj ET", isGroup: true),
            Form("EMC", isGroup: false),
            Form("/OC /MC0 BDC\n/Fe Do\nBT /F1 12 Tf 100 600 Td (INGROUP) Tj ET\nEMC", isGroup: true));
    }

    private static byte[] Build(string pageContent, string formContent, bool transparencyGroupForm, string formXObjects = "") => Build(
        "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [6 0 R] /D << /OFF [6 0 R] >> >> >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R " +
            "/Resources << /Font << /F1 5 0 R >> /XObject << /Fx 7 0 R >> /Properties << /MC0 6 0 R >> >> >>",
        Stream(pageContent),
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        "<< /Type /OCG /Name (Alpha) >>",
        Stream(formContent, "/Type /XObject /Subtype /Form /BBox [0 0 612 792] " +
            (transparencyGroupForm ? "/Group << /S /Transparency >> " : "") +
            "/Resources << /Font << /F1 5 0 R >> " + formXObjects + "/Properties << /MC0 6 0 R >> >> "));

    private static string Stream(string content, string entries = "")
    {
        var length = Encoding.Latin1.GetBytes(content).Length;
        return $"<< {entries}/Length {length} >>\nstream\n{content}\nendstream";
    }

    private static byte[] Build(params string[] bodies)
    {
        using var ms = new MemoryStream();
        void Write(string value)
        {
            var bytes = Encoding.Latin1.GetBytes(value);
            ms.Write(bytes, 0, bytes.Length);
        }

        Write("%PDF-1.7\n");
        var offsets = new long[bodies.Length + 1];
        for (var i = 0; i < bodies.Length; i++)
        {
            offsets[i + 1] = ms.Position;
            Write($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }

        var xref = ms.Position;
        Write($"xref\n0 {bodies.Length + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= bodies.Length; i++)
            Write($"{offsets[i]:D10} 00000 n \n");

        Write($"trailer\n<< /Root 1 0 R /Size {bodies.Length + 1} >>\nstartxref\n{xref}\n%%EOF");
        return ms.ToArray();
    }
}
