using System.Threading.Tasks;
using SkiaSharp;

namespace Excise.App.Services.Host;

/// <summary>
/// An annotation on the OS clipboard (#2643): in a form of Excise's own that Paste puts on a page again,
/// and as a picture or as text for other apps. Beside <see cref="ITextClipboard"/> and
/// <see cref="IImageClipboard"/>.
/// </summary>
internal interface IAnnotationClipboard
{
    /// <summary>Returns false when no clipboard is available. The caller keeps <paramref name="picture"/>.</summary>
    Task<bool> SetAsync(byte[] annotation, SKBitmap? picture, string? text);

    /// <summary>The annotation on the clipboard, or null when it holds something else.</summary>
    Task<byte[]?> GetAsync();
}
