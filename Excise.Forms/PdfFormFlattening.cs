using Excise.Core.Document;

namespace Excise.Forms;

/// <summary>Turns the fields of a form into page content.</summary>
public static class PdfFormFlattening
{
    /// <summary>
    /// Bake all current AcroForm field values into static page content and
    /// remove the interactive form. After flattening:
    ///   • Each field is page content wherever it was seen, drawn as its
    ///     appearance draws it. An answer too long for its box is drawn
    ///     smaller, a password as asterisks, and a hidden field not at all;
    ///   • Each widget annotation is removed from its host page's /Annots
    ///     array;
    ///   • The /AcroForm catalog entry is removed;
    ///   • Any cached page state (letters, text) is invalidated so subsequent
    ///     reads see the baked content.
    ///
    /// Call <see cref="Save(Stream)"/> afterwards to persist.
    ///
    /// Signature fields are skipped (their visual representation comes from
    /// the signature appearance, not /V) and their widget annotations are
    /// preserved.
    /// </summary>
    /// <returns>The number of fields flattened: 0 without a form, and signature fields are not counted.</returns>
    public static int FlattenAcroForm(this PdfDocument document) => AcroFormFlattener.FlattenDocument(document);
}
