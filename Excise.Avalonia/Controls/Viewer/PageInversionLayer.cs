using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Shows the page under it with its colours inverted (#2316). It is painted over the finished page,
/// so turning it on or off renders nothing again and the page caches hold the same pixels either
/// way. While <see cref="PdfViewerControl.InvertPages"/> is off it is hidden and draws nothing.
/// </summary>
internal sealed class PageInversionLayer : Control
{
    public static readonly StyledProperty<bool> InvertPagesProperty =
        PdfViewerControl.InvertPagesProperty.AddOwner<PageInversionLayer>();

    // Difference with white is inversion. This is a little short of white, so in the one pass paper
    // becomes #121212 and black ink #EDEDED: full contrast glares in a dark room. Avalonia blends
    // bitmaps this way, not brushes.
    private const int Shade = unchecked((int)0xFFEDEDED);
    private static WriteableBitmap? _shade;

    static PageInversionLayer() => IsHitTestVisibleProperty.OverrideDefaultValue<PageInversionLayer>(false);

    public PageInversionLayer() => IsVisible = false;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == InvertPagesProperty)
            IsVisible = change.GetNewValue<bool>();
    }

    public override void Render(DrawingContext context)
    {
        using (context.PushRenderOptions(new RenderOptions
        {
            BitmapBlendingMode = BitmapBlendingMode.Difference,
            BitmapInterpolationMode = BitmapInterpolationMode.None,
        }))
            context.DrawImage(_shade ??= CreateShade(), new Rect(Bounds.Size));
    }

    private static WriteableBitmap CreateShade()
    {
        var bitmap = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var pixels = bitmap.Lock();
        System.Runtime.InteropServices.Marshal.WriteInt32(pixels.Address, Shade);
        return bitmap;
    }
}
