namespace Excise.Objects.Filters;

/// <summary>
/// A JPEG codec for libraries that change pictures without drawing pages, as
/// <c>Excise.Assembly.PdfDocumentOptimizer</c> does. The libraries below
/// Excise.Rendering have no JPEG implementation of their own (DCTDecode is a
/// pass-through filter, see <c>FilterSupportMap</c>), so the caller supplies it:
/// <c>Excise.Rendering.PdfImageCodecs.CreateJpegCodec()</c> in the app and the CLI.
/// </summary>
public interface IPdfJpegCodec
{
    /// <summary>
    /// Decode a baseline or progressive JPEG to interleaved 8-bit samples with
    /// exactly <paramref name="components"/> channels (1 = gray, 3 = RGB).
    /// Returns null when the codestream does not describe an image of exactly
    /// <paramref name="width"/> × <paramref name="height"/> ×
    /// <paramref name="components"/>, or cannot be decoded.
    /// </summary>
    /// <param name="jpeg">The codestream.</param>
    /// <param name="width">The image dictionary's <c>/Width</c>.</param>
    /// <param name="height">The image dictionary's <c>/Height</c>.</param>
    /// <param name="components">1 or 3.</param>
    /// <param name="colorTransform">The <c>/DecodeParms /ColorTransform</c>
    /// value, when the image dictionary declares one.</param>
    byte[]? Decode(byte[] jpeg, int width, int height, int components, int? colorTransform);

    /// <summary>
    /// Encode interleaved 8-bit samples (1 or 3 channels) as a baseline JPEG
    /// that a PDF reader decodes with <c>/DCTDecode</c> and no
    /// <c>/DecodeParms</c>. Returns null when encoding is not possible.
    /// </summary>
    byte[]? Encode(byte[] samples, int width, int height, int components, int quality);
}
