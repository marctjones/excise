using static Excise.TestSupport.PdfPieces;

namespace Excise.TestSupport;

/// <summary>One page with form fields, and a hidden layer that a field can be in.</summary>
internal static class HiddenFieldFixtures
{
    internal static byte[] Pdf(string form, string[] annotations, params byte[][] objects) => Pdf(form, annotations, objects, script: form.Length == 0);

    internal static byte[] Pdf(string form, string[] annotations, byte[][] objects, bool script) => Build(
    [
        Obj("<< /Type /Catalog /Pages 2 0 R /AcroForm << " + form + " >> /OCProperties << /OCGs [6 0 R] /D << /OFF [6 0 R] >> >> "
            + (script ? "/Names << /JavaScript << /Names [(start) << /S /JavaScript /JS (app.alert\\(1\\)) >>] >> >>" : "") + " >>"),
        Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
        Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Annots [{string.Join(' ', annotations)}] >>"),
        Stream("", ""),
        Obj(HelveticaFont),
        Obj("<< /Type /OCG /Name (Internal) >>"),
        Obj("null"),
        Obj("null"),
        Obj("null"),
        .. objects,
    ]);
}
