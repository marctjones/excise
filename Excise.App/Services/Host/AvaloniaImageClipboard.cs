using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform; // SetBitmapAsync is an extension method here
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace Excise.App.Services.Host;

/// <summary>The production <see cref="IImageClipboard"/>, through the same window as <see cref="AvaloniaTextClipboard"/>.</summary>
internal sealed class AvaloniaImageClipboard : IImageClipboard
{
    /// <inheritdoc />
    public async Task<bool> SetImageAsync(SKBitmap image)
    {
        var clipboard = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)
            ?.MainWindow?.Clipboard;
        if (clipboard == null)
            return false;

        using var png = await Task.Run(() => image.Encode(SKEncodedImageFormat.Png, 100));
        using var stream = png.AsStream();
#pragma warning disable CA2000 // Windows and Linux hand the clipboard's data out when another app pastes it
        var bitmap = new Bitmap(stream);
#pragma warning restore CA2000
        await clipboard.SetBitmapAsync(bitmap);
        return true;
    }
}
