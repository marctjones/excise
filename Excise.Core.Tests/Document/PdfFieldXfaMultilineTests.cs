using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>
/// #1898: a static-XFA form's AcroForm shadow fields may not carry the /Ff
/// bit-12 multiline flag even when the template's own &lt;textEdit&gt; marks
/// the field <c>multiLine="1"</c>. <see cref="PdfField.IsMultiline"/> must OR
/// in that XFA signal instead of trusting only the AcroForm bit.
/// </summary>
public class PdfFieldXfaMultilineTests
{
    [Fact]
    public void IsMultiline_TrueFromXfaTemplate_WhenAcroFormFlagAbsent()
    {
        var pdf = XfaTestForms.BuildStaticMultilineFieldPdf();
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var form = doc.GetAcroForm();
        form.Should().NotBeNull();

        var notes = form!.FindField("Notes");
        notes.Should().NotBeNull();
        (notes!.Flags & 0x1000).Should().Be(0, "the AcroForm widget carries no /Ff at all in this fixture");
        notes.IsMultiline.Should().BeTrue(
            "the XFA template's <textEdit multiLine=\"1\"> must be read when the AcroForm flag is silent");
    }

    [Fact]
    public void IsMultiline_FalseFromXfaTemplate_WhenTextEditNotMultiline()
    {
        var pdf = XfaTestForms.BuildStaticMultilineFieldPdf();
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var form = doc.GetAcroForm();
        var shortField = form!.FindField("Short");
        shortField.Should().NotBeNull();
        shortField!.IsMultiline.Should().BeFalse(
            "a sibling field whose template textEdit has no multiLine attribute must stay single-line");
    }

    /// <summary>
    /// #1626: the template's names are memoized per document, so a later
    /// write to the template packet must be read, not answered from the memo.
    /// A stale "multi-line" decides how a field value's letters are laid out
    /// for extraction and therefore for redaction matching.
    /// </summary>
    [Fact]
    public void IsMultiline_FollowsATemplateRewrite_AfterTheFirstRead()
    {
        var pdf = XfaTestForms.BuildStaticMultilineFieldPdf();
        using var doc = PdfDocument.Open(new MemoryStream(pdf));
        doc.GetAcroForm()!.FindField("Notes")!.IsMultiline.Should().BeTrue();
        doc.GetAcroForm()!.FindField("Notes")!.IsMultiline.Should().BeTrue("a second read answers the same");

        var xfa = (Excise.Objects.Primitives.PdfStream)doc.Resolve(
            ((Excise.Objects.Primitives.PdfDictionary)doc.Resolve(doc.Catalog.GetOptional("AcroForm")!)).GetOptional("XFA")!);
        var rewritten = Encoding.UTF8.GetString(xfa.DecodedData).Replace("multiLine=\"1\"", "");
        xfa.DecodedData = Encoding.UTF8.GetBytes(rewritten);

        doc.GetAcroForm()!.FindField("Notes")!.IsMultiline.Should().BeFalse(
            "the template no longer marks the field multi-line, and a memo of the old packet must not say it does");
    }

    [Fact]
    public void IsMultiline_AcroFormFlagAlone_StillWorks_WhenNoXfaTemplate()
    {
        // A minimal AcroForm-only form (no /XFA at all): the pre-existing
        // /Ff bit-12 path must be untouched.
        var pdf = BuildPlainAcroFormMultilinePdf();
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var field = doc.GetAcroForm()!.FindField("Notes");
        field.Should().NotBeNull();
        field!.IsMultiline.Should().BeTrue("the plain /Ff bit-12 flag must still be honored with no XFA present");
    }

    private static byte[] BuildPlainAcroFormMultilinePdf()
    {
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [5 0 R] >>",
            RawPdf.Stream(""),
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Notes) /Ff 4096 /Rect [72 660 300 720] /P 3 0 R >>",
        ]);
    }
}
