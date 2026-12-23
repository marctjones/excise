using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Shows the page under it with its colours inverted (#2316), except its photos (#2615). It is painted over the finished page,
/// so turning it on or off renders nothing again and the page caches hold the same pixels either
/// way. While <see cref="PdfViewerControl.InvertPages"/> is off it is hidden and draws nothing.
/// </summary>
internal sealed class PageInversionLayer : Control
{
    public static readonly StyledProperty<bool> InvertPagesProperty =
        PdfViewerControl.InvertPagesProperty.AddOwner<PageInversionLayer>();

    /// <summary>Areas to leave as they are, as fractions of the page.</summary>
    public static readonly StyledProperty<IReadOnlyList<Rect>> PhotoAreasProperty =
        AvaloniaProperty.Register<PageInversionLayer, IReadOnlyList<Rect>>(nameof(PhotoAreas), []);

    public IReadOnlyList<Rect> PhotoAreas
    {
        get => GetValue(PhotoAreasProperty);
        set => SetValue(PhotoAreasProperty, value);
    }

    // Difference with white is inversion. This is a little short of white, so in the one pass paper
    // becomes #121212 and black ink #EDEDED: full contrast glares in a dark room. Avalonia blends
    // bitmaps this way, not brushes.
    private const int Shade = unchecked((int)0xFFEDEDED);
    private static WriteableBitmap? _shade;

    private Geometry? _aroundPhotos;
    private Size _aroundPhotosSize;

    static PageInversionLayer()
    {
        IsHitTestVisibleProperty.OverrideDefaultValue<PageInversionLayer>(false);
        AffectsRender<PageInversionLayer>(PhotoAreasProperty);
    }

    public PageInversionLayer() => IsVisible = false;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == InvertPagesProperty)
            IsVisible = change.GetNewValue<bool>();
        else if (change.Property == PhotoAreasProperty)
            _aroundPhotos = null;
    }

    public override void Render(DrawingContext context)
    {
        // One clip and one draw: several rectangles side by side would show seams where they meet.
        using var clip = PhotoAreas.Count > 0 ? context.PushGeometryClip(AroundPhotos()) : default(DrawingContext.PushedState?);
        using (context.PushRenderOptions(new RenderOptions
        {
            BitmapBlendingMode = BitmapBlendingMode.Difference,
            BitmapInterpolationMode = BitmapInterpolationMode.None,
        }))
            context.DrawImage(_shade ??= CreateShade(), new Rect(Bounds.Size));
    }

    private Geometry AroundPhotos()
    {
        var size = Bounds.Size;
        if (_aroundPhotos is { } known && _aroundPhotosSize == size)
            return known;

        var photos = new GeometryGroup { FillRule = FillRule.NonZero };
        foreach (var area in PhotoAreas)
            photos.Children.Add(new RectangleGeometry(new Rect(
                area.X * size.Width, area.Y * size.Height, area.Width * size.Width, area.Height * size.Height)));
        _aroundPhotosSize = size;
        return _aroundPhotos = new CombinedGeometry(
            GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(size)), photos);
    }

    private static WriteableBitmap CreateShade()
    {
        var bitmap = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var pixels = bitmap.Lock();
        System.Runtime.InteropServices.Marshal.WriteInt32(pixels.Address, Shade);
        return bitmap;
    }
}
