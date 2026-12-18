namespace Excise.App.Models;

/// <summary>
/// A rectangle in viewer device-independent pixels, top-left origin (#2150). It is the shape of
/// the view-model's <c>CurrentRedactionArea</c>, which was an Avalonia <c>Rect</c>; page
/// coordinates go through <see cref="Excise.Core.Document.PdfPageRect"/>.
/// </summary>
internal readonly record struct ViewerRect(double X, double Y, double Width, double Height);
