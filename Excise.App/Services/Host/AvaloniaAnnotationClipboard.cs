using System.IO;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Input.Platform; // TryGetValueAsync is an extension method here
using Avalonia.Media.Imaging;
using Excise.Rendering;
using Excise.Rendering.Skia;
using SkiaSharp;

namespace Excise.App.Services.Host;

/// <summary>The production <see cref="IAnnotationClipboard"/>, through the same window as <see cref="AvaloniaTextClipboard"/>.</summary>
internal sealed class AvaloniaAnnotationClipboard : IAnnotationClipboard
{
    private static readonly DataFormat<byte[]> Format = DataFormat.CreateBytesApplicationFormat("excise-annotation");

    /// <inheritdoc />
    public async Task<bool> SetAsync(byte[] annotation, SKBitmap? picture, string? text)
    {
        if (MainTopLevel.Current?.Clipboard is not { } clipboard)
            return false;

        var item = new DataTransferItem();
        item.Set(Format, annotation);
        if (picture != null)
        {
            using var stream = new MemoryStream(BitmapPng.ToArray(picture));
#pragma warning disable CA2000 // Windows and Linux hand the clipboard's data out when another app pastes it
            item.SetBitmap(new Bitmap(stream));
#pragma warning restore CA2000
        }
        if (!string.IsNullOrEmpty(text))
            item.SetText(text);

#pragma warning disable CA2000 // the clipboard owns it from here
        var transfer = new DataTransfer();
        transfer.Add(item);
        await clipboard.SetDataAsync(transfer);
#pragma warning restore CA2000
        return true;
    }

    /// <inheritdoc />
    public async Task<byte[]?> GetAsync() =>
        MainTopLevel.Current?.Clipboard is { } clipboard ? await clipboard.TryGetValueAsync(Format) : null;
}
