using Excise.Core.Graphics;

namespace Excise.Formats.Shared;

/// <summary>A decoded picture, and the resolution its file states.</summary>
internal readonly record struct PackagePicture(PdfImage Image, (double X, double Y)? Dpi);

/// <summary>
/// Decodes a PNG, JPEG or TIFF file, which Excise.Core and this library do not do themselves.
/// It throws <see cref="InvalidDataException"/> for one it cannot read.
/// </summary>
internal delegate PackagePicture PackagePictureReader(byte[] file, string name);
