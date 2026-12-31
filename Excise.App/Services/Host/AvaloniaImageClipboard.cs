using System.IO;
using System.Threading.Tasks;
using Avalonia.Input.Platform; // SetBitmapAsync is an extension method here
using Avalonia.Media.Imaging;
using Excise.Rendering;
using Excise.Rendering.Skia;
using SkiaSharp;

namespace Excise.App.Services.Host;

/// <summary>The production <see cref="IImageClipboard"/>, through the same window as <see cref="AvaloniaTextClipboard"/>.</summary>
internal sealed class AvaloniaImageClipboard : IImageClipboard
{
    /// <inheritdoc />
    public async Task<bool> SetImageAsync(SKBitmap image)
    {
        if (MainTopLevel.Current?.Clipboard is not { } clipboard)
            return false;

        using var stream = new MemoryStream(await Task.Run(() => BitmapPng.ToArray(image)));
#pragma warning disable CA2000 // Windows and Linux hand the clipboard's data out when another app pastes it
        var bitmap = new Bitmap(stream);
#pragma warning restore CA2000
        await clipboard.SetBitmapAsync(bitmap);
        return true;
    }
}
