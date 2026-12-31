using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Excise.Objects.Filters.Ccitt;
using Excise.Objects.Primitives;
using Excise.Formats.DjVu.Color;
using Excise.Formats.DjVu.Mask;
using SkiaSharp;
using Excise.Formats.Pictures;
using Excise.Rendering;
using Excise.Rendering.Images.Decoding;

namespace Excise.Formats.DjVu;

/// <summary>
/// One DjVu page made ready for a PDF. The black and white layer keeps every pixel, as fax data. Color layers
/// become JPEGs, at the resolution they have.
/// </summary>
internal sealed class DjVuPageLayers
{
    private const int JpegQuality = 90;

    /// <summary>
    /// Pictures that one page's colored shapes may take. Beyond it a shape goes with the others of its color, and
    /// where it overlaps another color the wrong one may be on top.
    /// </summary>
    private const int ColoredPictures = 256;

    /// <summary>Colored shapes that cover more than this part of the page, one in so many, are a drawing and not text.</summary>
    private const int CoveredPart = 4;

    private readonly DjVuPageInfo _info;
    private readonly DjVuText? _text;
    private readonly List<Picture> _pictures = [];

    /// <summary>A picture and its place, in the page's pixels from the bottom left.</summary>
    /// <param name="Image">The image, or a stencil that Color is painted through.</param>
    /// <param name="Mask">Where the image shows, or null for everywhere.</param>
    private sealed record Picture(
        PdfStream Image, PdfStream? Mask, int Left, int Bottom, int Width, int Height, (byte Red, byte Green, byte Blue)? Color);

    private DjVuPageLayers(DjVuPageInfo info, DjVuText? text) => (_info, _text) = (info, text);

    /// <exception cref="DjVuFormatException">The page is damaged.</exception>
    public static DjVuPageLayers Read(DjVuPage page)
    {
        var layers = new DjVuPageLayers(page.Info, TextOf(page));
        var background = page.DecodeBackground() ?? DecodeJpeg(page.BackgroundJpeg);
        if (background != null)
        {
            var scale = Scale(page.Info, background);
            layers._pictures.Add(new Picture(Jpeg(background), null, 0, 0, background.Width * scale, background.Height * scale, null));
        }

        if (page.DecodeMask() is { } shapes)
        {
            if (page.ReadPalette() is { } palette)
                layers.AddColored(background, shapes, palette);
            else
                layers.AddMask(page, shapes.Draw());
        }
        else if (page.FaxMask is { } fax)
        {
            layers.AddMask(page, DjVuFaxMask.Decode(fax));
        }
        return layers;
    }

    /// <summary>The page's text, or null when it is damaged: the picture can be read without it.</summary>
    private static DjVuText? TextOf(DjVuPage page)
    {
        try
        {
            return page.ReadText();
        }
        catch (DjVuFormatException)
        {
            return null;
        }
    }

    /// <summary>The page, without what is on it.</summary>
    public static PdfDictionary Page(DjVuPageInfo info, PdfReference parent)
    {
        var points = 72.0 / info.Dpi;
        var page = new PdfDictionary();
        page.SetName("Type", "Page");
        page["MediaBox"] = new PdfArray(
            new PdfInteger(0), new PdfInteger(0), new PdfReal(info.Width * points), new PdfReal(info.Height * points));
        if (info.Rotation != 0)
            page.SetInt("Rotate", info.Rotation);
        page["Parent"] = parent;
        return page;
    }

    /// <summary>Name the objects that <see cref="ToObjects"/> makes, the first of which gets the number <paramref name="first"/>.</summary>
    public static void Connect(PdfDictionary page, int first)
    {
        page["Contents"] = new PdfReference(first, 0);
        page["Resources"] = new PdfReference(first + 1, 0);
    }

    /// <summary>The most objects <see cref="ToObjects"/> makes of a page.</summary>
    public static int MostObjects(DjVuPage page)
    {
        // The content, the resources and a text font; then a background, and a foreground with its mask.
        const int others = 6;
        try
        {
            return others + (page.ReadPalette() is { } palette ? ColoredPictures + palette.Colors.Count + 1 : 0);
        }
        catch (DjVuFormatException)
        {
            return others; // Reading the page says so.
        }
    }

    /// <summary>The page's content, its resources, and what these name.</summary>
    /// <param name="first">The number of the first.</param>
    /// <param name="font">The document's font for text behind pictures.</param>
    public IReadOnlyList<PdfObject> ToObjects(int first, HiddenTextFont font)
    {
        var resources = new PdfDictionary();
        var objects = new List<PdfObject> { PdfNull.Instance, resources };
        PdfReference Add(PdfObject added)
        {
            objects.Add(added);
            return new PdfReference(first + objects.Count - 1, 0);
        }

        var points = 72.0 / _info.Dpi;
        var content = new StringBuilder();
        content.Append(CultureInfo.InvariantCulture, $"q {points:0.########} 0 0 {points:0.########} 0 0 cm\n");
        var images = new PdfDictionary();
        foreach (var picture in _pictures)
        {
            if (picture.Mask != null)
                picture.Image["Mask"] = Add(picture.Mask);
            var name = $"Im{images.Count + 1}";
            images[name] = Add(picture.Image);
            content.Append("q ");
            if (picture.Color is var (red, green, blue))
                content.Append(CultureInfo.InvariantCulture, $"{red / 255.0:0.####} {green / 255.0:0.####} {blue / 255.0:0.####} rg ");
            content.Append(CultureInfo.InvariantCulture, $"{picture.Width} 0 0 {picture.Height} {picture.Left} {picture.Bottom} cm /{name} Do Q\n");
        }

        content.Append("Q\n");

        if (images.Count > 0)
            resources["XObject"] = images;
        var text = font.NewPage();
        if (_text?.Page is { } zone && text.Write(content, zone, points, _info.Rotation))
        {
            var fonts = new PdfDictionary();
            fonts[HiddenTextFont.Name] = text.Font(Add);
            resources["Font"] = fonts;
        }
        objects[0] = PdfStream.CreateCompressed(Encoding.ASCII.GetBytes(content.ToString()));
        return objects;
    }

    /// <summary>A link's area on the PDF page. DjVu gives it on the page as shown, PDF on the page before turning.</summary>
    public static PdfArray AreaOf(DjVuLink link, DjVuPageInfo info)
    {
        double left = link.Left, bottom = link.Bottom, right = left + link.Width, top = bottom + link.Height;
        (left, bottom, right, top) = info.Rotation switch
        {
            90 => (info.Width - top, left, info.Width - bottom, right),
            180 => (info.Width - right, info.Height - top, info.Width - left, info.Height - bottom),
            270 => (bottom, info.Height - right, top, info.Height - left),
            _ => (left, bottom, right, top),
        };
        var points = 72.0 / info.Dpi;
        return new PdfArray(
            new PdfReal(left * points), new PdfReal(bottom * points), new PdfReal(right * points), new PdfReal(top * points));
    }

    private void AddMask(DjVuPage page, Bitmap mask)
    {
        if (mask.Width == 0 || mask.Height == 0)
            return;
        if ((page.DecodeForeground() ?? DecodeJpeg(page.ForegroundJpeg)) is not { } colors)
        {
            _pictures.Add(new Picture(Stencil(mask), null, 0, 0, mask.Width, mask.Height, (0, 0, 0)));
            return;
        }

        // A layer reaches past the page by up to one of its pixels, and PDF stretches a mask over the whole picture.
        var scale = Scale(_info, colors);
        var (width, height) = (colors.Width * scale, colors.Height * scale);
        var stretched = new Bitmap(width, height);
        stretched.Place(mask, 0, height - mask.Height);
        _pictures.Add(new Picture(Jpeg(colors), Stencil(stretched), 0, 0, width, height, null));
    }

    /// <summary>
    /// Shapes with a color each, painted in their order. Those of one color share a picture unless another color
    /// may have been painted over the place since.
    /// </summary>
    private void AddColored(ColorImage? background, ShapeImage shapes, DjVuPalette palette)
    {
        var groups = new List<ShapeGroup>();
        for (var i = 0; i < shapes.Placed.Count; i++)
        {
            var placed = shapes.Placed[i];
            if (placed.Shape.Width == 0 || placed.Shape.Height == 0)
                continue;
            var color = palette.ColorOf(i);
            var at = groups.Count - 1;
            while (at >= 0 && groups[at].Color != color && (groups.Count >= ColoredPictures || !groups[at].Overlaps(placed)))
                at--;
            if (at < 0 || groups[at].Color != color)
            {
                groups.Add(new ShapeGroup(color));
                at = groups.Count - 1;
            }
            groups[at].Add(placed);
        }

        var pixels = (long)_info.Width * _info.Height;
        if (groups.Count > 1 && pixels <= DjVuLimits.ColorPixels && shapes.Draw().CountBlack() > pixels / CoveredPart)
        {
            AddFlat(background, shapes, palette);
            return;
        }
        foreach (var group in groups)
        {
            var (left, top) = (Math.Max(0, group.Left), Math.Max(0, group.Top));
            var (width, height) = (Math.Min(shapes.Width, group.Right) - left, Math.Min(shapes.Height, group.Bottom) - top);
            if (width <= 0 || height <= 0)
                continue;
            var mask = new Bitmap(width, height);
            foreach (var placed in group.Shapes)
                mask.Place(placed.Shape, placed.Left - left, placed.Top - top);
            _pictures.Add(new Picture(Stencil(mask), null, left, shapes.Height - top - height, width, height, group.Color));
        }
    }

    /// <summary>
    /// The whole page as one picture, without loss. Some programs store a drawing as thousands of colored shapes side
    /// by side, and painted one after the other they would show light edges where they touch. It takes more memory and
    /// a larger file, so ordinary colored text is not stored this way.
    /// </summary>
    private void AddFlat(ColorImage? background, ShapeImage shapes, DjVuPalette palette)
    {
        var flat = DjVuRaster.Draw(_info, background, shapes, palette);
        var image = PdfStream.CreateCompressed(flat.Pixels);
        foreach (var (key, value) in NewImage(flat.Width, flat.Height, 8))
            image[key] = value;
        image.SetName("ColorSpace", "DeviceRGB");
        image.SetBool("Interpolate", true);
        _pictures.Clear();
        _pictures.Add(new Picture(image, null, 0, 0, flat.Width, flat.Height, null));
    }

    private sealed class ShapeGroup((byte Red, byte Green, byte Blue) color)
    {
        public (byte Red, byte Green, byte Blue) Color { get; } = color;

        public List<PlacedShape> Shapes { get; } = [];

        public int Left { get; private set; } = int.MaxValue;

        public int Top { get; private set; } = int.MaxValue;

        public int Right { get; private set; } = int.MinValue;

        public int Bottom { get; private set; } = int.MinValue;

        public bool Overlaps(PlacedShape placed) =>
            placed.Left < Right && placed.Left + placed.Shape.Width > Left
            && placed.Top < Bottom && placed.Top + placed.Shape.Height > Top;

        public void Add(PlacedShape placed)
        {
            Shapes.Add(placed);
            Left = Math.Min(Left, placed.Left);
            Top = Math.Min(Top, placed.Top);
            Right = Math.Max(Right, placed.Left + placed.Shape.Width);
            Bottom = Math.Max(Bottom, placed.Top + placed.Shape.Height);
        }
    }

    /// <summary>
    /// How many of the page's pixels one of the layer's covers, each way: the page's size divided by it and
    /// rounded up is the layer's size (10.3 of the DjVu reference).
    /// </summary>
    private static int Scale(DjVuPageInfo page, ColorImage layer)
    {
        var scale = Math.Max(1, (int)Math.Round((double)page.Width / layer.Width));
        while ((page.Width + scale - 1) / scale > layer.Width || (page.Height + scale - 1) / scale > layer.Height)
            scale++;
        return scale;
    }

    private static PdfStream Stencil(Bitmap mask)
    {
        var parameters = new PdfDictionary();
        parameters.SetInt("K", -1);
        parameters.SetInt("Columns", mask.Width);
        parameters.SetInt("Rows", mask.Height);
        var image = NewImage(mask.Width, mask.Height, 1);
        image.SetBool("ImageMask", true);
        image.SetName("Filter", "CCITTFaxDecode");
        image["DecodeParms"] = parameters;
        return new PdfStream(image, CcittFaxEncoder.EncodeGroup4(mask.Bits, mask.Width, mask.Height));
    }

    private static PdfStream Jpeg(ColorImage picture)
    {
        var pixels = picture.Pixels;
        if (picture.Channels == 3)
        {
            pixels = new byte[4L * picture.Width * picture.Height];
            for (int from = 0, to = 0; from < picture.Pixels.Length; from += 3, to += 4)
            {
                picture.Pixels.AsSpan(from, 3).CopyTo(pixels.AsSpan(to));
                pixels[to + 3] = 255;
            }
        }
        var info = new SKImageInfo(picture.Width, picture.Height,
            picture.Channels == 3 ? SKColorType.Rgba8888 : SKColorType.Gray8, SKAlphaType.Opaque);
        using var copy = SKImage.FromPixelCopy(info, pixels);
        // Null for a side of more than 65,500 pixels, the most that a JPEG holds.
        using var jpeg = copy?.Encode(SKEncodedImageFormat.Jpeg, JpegQuality)
            ?? throw new DjVuFormatException("A picture in the DjVu file is too large.");

        var image = NewImage(picture.Width, picture.Height, 8);
        image.SetName("ColorSpace", picture.Channels == 3 ? "DeviceRGB" : "DeviceGray");
        image.SetName("Filter", "DCTDecode");
        image.SetBool("Interpolate", true);
        return new PdfStream(image, jpeg.ToArray());
    }

    private static PdfDictionary NewImage(int width, int height, int bits)
    {
        var image = new PdfDictionary();
        image.SetName("Type", "XObject");
        image.SetName("Subtype", "Image");
        image.SetInt("Width", width);
        image.SetInt("Height", height);
        image.SetInt("BitsPerComponent", bits);
        return image;
    }

    /// <summary>A layer that the file stores as a JPEG. Few do.</summary>
    private static ColorImage? DecodeJpeg(ReadOnlyMemory<byte>? file)
    {
        if (file is not { } bytes)
            return null;
        var jpeg = bytes.ToArray();
        if (JpegPictureDecoder.ReadHeader(jpeg) is not { } header)
            throw new DjVuFormatException("A picture in the DjVu file is damaged.");
        if ((long)header.Width * header.Height > ImagePages.MaxDecodedPixels)
            throw new DjVuFormatException("A picture in the DjVu file is too large.");
        var (rgb, width, height) = JpegPictureDecoder.DecodeRgb(jpeg, ImagePages.MaxDecodedPixels)
            ?? throw new DjVuFormatException("A picture in the DjVu file is damaged.");
        var picture = new ColorImage(width, height, 3);
        rgb.CopyTo(picture.Pixels, 0);
        return picture;
    }
}
