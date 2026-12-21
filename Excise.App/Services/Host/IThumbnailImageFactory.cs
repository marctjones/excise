using Avalonia.Media;
using SkiaSharp;

namespace Excise.App.Services.Host;

/// <summary>
/// Turns a rendered thumbnail into the image the sidebar binds to, and releases it again
/// (#2436). The thumbnail session decides which pages hold an image; the host owns what an
/// image is, so the view model never names <c>Avalonia.Media.Imaging</c>.
/// </summary>
internal interface IThumbnailImageFactory
{
    /// <summary>
    /// A bindable copy of <paramref name="bitmap"/>, or <see langword="null"/> when it has no
    /// pixels. Called on the UI thread; the caller keeps ownership of <paramref name="bitmap"/>.
    /// </summary>
    IImage? Create(SKBitmap bitmap);

    /// <summary>Frees an image <see cref="Create"/> returned, once nothing binds to it.</summary>
    void Release(IImage image);
}

/// <summary>The production <see cref="IThumbnailImageFactory"/>: an Avalonia <c>WriteableBitmap</c>.</summary>
internal sealed class AvaloniaThumbnailImageFactory : IThumbnailImageFactory
{
    /// <summary>The one instance; it holds no state.</summary>
    internal static readonly AvaloniaThumbnailImageFactory Instance = new();

    private AvaloniaThumbnailImageFactory()
    {
    }

    /// <inheritdoc />
    public IImage? Create(SKBitmap bitmap) => Excise.Avalonia.Imaging.SkiaInterop.ToAvaloniaBitmap(bitmap);

    /// <inheritdoc />
    public void Release(IImage image) => (image as System.IDisposable)?.Dispose();
}
