using Excise.Objects.Primitives;

namespace Excise.Content.Text;

/// <summary>
/// Reads the letters of a page that are not in its content stream: field values, widget appearances and notes.
/// It is separate because reading them needs the document's form and comments.
/// </summary>
internal interface IFormAnnotationLetters
{
    /// <summary>While an appearance is walked, the "AcroForm:" font name that its letters carry; otherwise null.</summary>
    string? AppearanceFontName { get; }

    /// <summary>While an appearance is walked, the widget it belongs to (#2041); otherwise null.</summary>
    PdfDictionary? AppearanceWidget { get; }

    void EmitFormFieldLetters();

    void EmitMarkupAnnotationLetters();
}
