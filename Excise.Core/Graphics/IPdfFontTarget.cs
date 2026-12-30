using Excise.Objects.Primitives;

namespace Excise.Core.Graphics;

/// <summary>The file that a font is written into. <c>PdfDocument</c> is one.</summary>
internal interface IPdfFontTarget : IPdfObjectSource
{
    /// <summary>Adds an object to the file and returns a reference to it.</summary>
    PdfReference AddIndirectObject(PdfObject obj);

    /// <summary>Changes the objects of a font that the file already holds, which stay known as that font's.</summary>
    void UpdateEmbeddedFontObject(object fontProgramIdentity, Action update);

    /// <summary>Runs <paramref name="action"/> each time before the file is written.</summary>
    void RegisterPreSaveAction(Action action);
}
