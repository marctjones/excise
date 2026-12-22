using System.Threading.Tasks;
using SkiaSharp;

namespace Excise.App.Services.Host;

/// <summary>Puts a picture on the OS clipboard (#2327), as <see cref="ITextClipboard"/> does text.</summary>
internal interface IImageClipboard
{
    /// <summary>Returns false when no clipboard is available. The caller keeps <paramref name="image"/>.</summary>
    Task<bool> SetImageAsync(SKBitmap image);
}
