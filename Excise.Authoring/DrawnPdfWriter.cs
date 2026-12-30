using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;

namespace Excise.Authoring;

/// <summary>
/// Writes a PDF whose pages are already drawn (#2374): shapes, glyph outlines and pictures with
/// settled colours and positions, as the renderer drew them. Nothing of the original file gets in: no
/// fonts, forms, scripts or metadata.
/// </summary>
/// <remarks>
/// Text is a Type 3 font of the outlines that were drawn, with a <c>/ToUnicode</c> map, so it looks as
/// drawn and can still be searched and copied (ISO 32000-2 §9.6.4, §9.10.3). A glyph gets into the file
/// only when a page shows it.
/// </remarks>
internal sealed class DrawnPdfWriter : IDisposable
{
    private const int GlyphsPerFont = 256;

    private readonly PdfDocument _document = PdfDocument.CreateNew();
    private readonly List<GlyphFont> _fonts = [];
    private readonly Dictionary<(string Outline, string Text, double Advance), DrawnGlyph> _glyphs = [];
    private readonly Dictionary<string, PdfReference> _images = new(StringComparer.Ordinal);
    private readonly Dictionary<int, PdfReference> _alphas = [];

    private sealed record GlyphFont(PdfDictionary Dictionary, PdfReference Reference, List<GlyphShape> Glyphs);

    private readonly record struct GlyphShape(PdfReference Procedure, string Text, double Advance, PdfRectangle Bounds);

    /// <summary>
    /// Add a page. Its content is in units of 1/<paramref name="unitsPerPoint"/> point, counted from the
    /// page's top left corner downwards.
    /// </summary>
    public void AddPage(double widthPoints, double heightPoints, double unitsPerPoint, DrawnContent content)
    {
        var page = _document.Pages.AddBlank(widthPoints, heightPoints);
        page.Dictionary["Resources"] = content.Resources();
        var scale = 1 / unitsPerPoint;
        var start = $"{PdfNumberFormatter.Format(scale)} 0 0 {PdfNumberFormatter.Format(-scale)} 0 {PdfNumberFormatter.Format(heightPoints)} cm\n";
        page.SetContentStreamBytes(Encoding.ASCII.GetBytes(start + content.Text));
    }

    /// <summary>Start the content of a page or a group.</summary>
    public DrawnContent NewContent() => new(this);

    /// <summary>
    /// A glyph whose outline is written in thousandths of its font size, y upwards. The same shape with
    /// the same text is stored once for the whole document.
    /// </summary>
    public DrawnGlyph Glyph(string outline, string text, double advance, PdfRectangle bounds)
    {
        advance = Math.Round(advance, 1);
        if (_glyphs.TryGetValue((outline, text, advance), out var known))
            return known;

        if (_fonts.Count == 0 || _fonts[^1].Glyphs.Count == GlyphsPerFont)
        {
            var dictionary = new PdfDictionary();
            _fonts.Add(new GlyphFont(dictionary, _document.AddIndirectObject(dictionary), []));
        }

        var font = _fonts[^1];
        var procedure =
            $"{PdfNumberFormatter.Format(advance)} 0 {PdfNumberFormatter.Format(bounds.Left)} {PdfNumberFormatter.Format(bounds.Bottom)} {PdfNumberFormatter.Format(bounds.Right)} {PdfNumberFormatter.Format(bounds.Top)} d1\n{outline}";
        var glyph = new DrawnGlyph(_fonts.Count - 1, (byte)font.Glyphs.Count, advance);
        font.Glyphs.Add(new GlyphShape(AddStream(procedure), text, advance, bounds));
        _glyphs.Add((outline, text, advance), glyph);
        return glyph;
    }

    /// <summary>Add a picture, or find the same one again. <paramref name="alpha"/> has one byte a pixel.</summary>
    public PdfReference Image(byte[] samples, int width, int height, DrawnImageFormat format, byte[]? alpha)
    {
        var key = Convert.ToHexString(SHA256.HashData(samples)) + $"/{width}/{height}/{format}/" +
            (alpha == null ? "" : Convert.ToHexString(SHA256.HashData(alpha)));
        if (_images.TryGetValue(key, out var known))
            return known;

        var image = PdfImageXObject.NewImage(
            PdfStream.CreateCompressed(samples), width, height,
            format == DrawnImageFormat.Rgb ? "DeviceRGB" : "DeviceGray");
        if (format == DrawnImageFormat.Bilevel)
            image.SetInt("BitsPerComponent", 1);
        if (alpha != null)
        {
            image["SMask"] = _document.AddIndirectObject(PdfImageXObject.NewImage(
                PdfStream.CreateCompressed(alpha), width, height, "DeviceGray"));
        }
        return _images[key] = _document.AddIndirectObject(image);
    }

    /// <summary>Finish the fonts and write the file.</summary>
    public void Save(Stream output, PdfEncryptionOptions? encryption = null)
    {
        foreach (var font in _fonts)
            FinishFont(font);
        _document.Save(output, encryption);
    }

    public void Dispose() => _document.Dispose();

    internal PdfReference FontReference(int font) => _fonts[font].Reference;

    internal PdfReference Alpha(int alpha)
    {
        if (_alphas.TryGetValue(alpha, out var known))
            return known;
        var state = new PdfDictionary();
        state.SetName("Type", "ExtGState");
        state.SetNumber("ca", Math.Round(alpha / 255.0, 4));
        state.SetNumber("CA", Math.Round(alpha / 255.0, 4));
        return _alphas[alpha] = _document.AddIndirectObject(state);
    }

    /// <summary>A transparency group (§11.6.6) covering <paramref name="width"/> × <paramref name="height"/> units.</summary>
    internal PdfReference Group(DrawnContent content, double width, double height)
    {
        var form = PdfStream.CreateCompressed(Encoding.ASCII.GetBytes(content.Text));
        form.SetName("Type", "XObject");
        form.SetName("Subtype", "Form");
        form["BBox"] = PdfArray.FromRectangle(0, 0, width, height);
        form["Resources"] = content.Resources();
        var group = new PdfDictionary();
        group.SetName("S", "Transparency");
        group.SetName("CS", "DeviceRGB");
        form["Group"] = group;
        return _document.AddIndirectObject(form);
    }

    private PdfReference AddStream(string content) =>
        _document.AddIndirectObject(PdfStream.CreateCompressed(Encoding.UTF8.GetBytes(content)));

    private void FinishFont(GlyphFont font)
    {
        var dictionary = font.Dictionary;
        var procedures = new PdfDictionary();
        var names = new PdfArray { 0 };
        var widths = new PdfArray();
        var box = new PdfRectangle(0, 0, 0, 0);
        for (var code = 0; code < font.Glyphs.Count; code++)
        {
            var glyph = font.Glyphs[code];
            procedures["g" + code] = glyph.Procedure;
            names.Add((PdfObject)new PdfName("g" + code));
            widths.Add(glyph.Advance);
            box = new PdfRectangle(
                Math.Min(box.Left, glyph.Bounds.Left), Math.Min(box.Bottom, glyph.Bounds.Bottom),
                Math.Max(box.Right, glyph.Bounds.Right), Math.Max(box.Top, glyph.Bounds.Top));
        }

        var encoding = new PdfDictionary();
        encoding.SetName("Type", "Encoding");
        encoding["Differences"] = names;

        dictionary.SetName("Type", "Font");
        dictionary.SetName("Subtype", "Type3");
        dictionary["FontMatrix"] = PdfArray.FromMatrix(0.001, 0, 0, 0.001, 0, 0);
        dictionary["FontBBox"] = PdfArray.FromRectangle(
            Math.Floor(box.Left), Math.Floor(box.Bottom), Math.Ceiling(box.Right), Math.Ceiling(box.Top));
        dictionary["CharProcs"] = procedures;
        dictionary["Encoding"] = encoding;
        dictionary.SetInt("FirstChar", 0);
        dictionary.SetInt("LastChar", font.Glyphs.Count - 1);
        dictionary["Widths"] = widths;
        dictionary["Resources"] = new PdfDictionary();
        dictionary["ToUnicode"] = AddStream(ToUnicode(font.Glyphs));
    }

    private static string ToUnicode(List<GlyphShape> glyphs)
    {
        var map = new StringBuilder(
            "/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n" +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
            "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n" +
            "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n");
        // A bfchar section holds at most 100 entries.
        foreach (var chunk in glyphs.Select((glyph, code) => (glyph.Text, code)).Where(g => g.Text.Length > 0).Chunk(100))
        {
            map.Append(CultureInfo.InvariantCulture, $"{chunk.Length} beginbfchar\n");
            foreach (var (text, code) in chunk)
                map.Append(CultureInfo.InvariantCulture, $"<{code:X2}> <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text))}>\n");
            map.Append("endbfchar\n");
        }
        return map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString();
    }
}

internal enum DrawnImageFormat
{
    /// <summary>One bit a pixel, 1 white, rows padded to bytes.</summary>
    Bilevel,

    /// <summary>One byte a pixel.</summary>
    Gray,

    /// <summary>Three bytes a pixel.</summary>
    Rgb,
}

/// <summary>Where a glyph is in the drawn file's fonts, and its advance in thousandths.</summary>
internal readonly record struct DrawnGlyph(int Font, byte Code, double Advance);

/// <summary>The content stream of a page or group being drawn, and the resources it uses.</summary>
internal sealed class DrawnContent(DrawnPdfWriter writer)
{
    private readonly StringBuilder _text = new();
    private readonly SortedSet<int> _fonts = [];
    private readonly SortedSet<int> _alphas = [];
    private readonly List<PdfReference> _objects = [];

    public string Text => _text.ToString();

    public DrawnContent Op(string name)
    {
        _text.Append(name).Append('\n');
        return this;
    }

    public DrawnContent Number(double value)
    {
        AppendNumber(_text, value, 2);
        _text.Append(' ');
        return this;
    }

    public DrawnContent Matrix(double a, double b, double c, double d, double e, double f)
    {
        foreach (var scale in (ReadOnlySpan<double>)[a, b, c, d])
        {
            AppendNumber(_text, scale, 6);
            _text.Append(' ');
        }
        return Number(e).Number(f);
    }

    /// <summary>Path operators already written with <see cref="AppendNumber"/>.</summary>
    public DrawnContent Raw(StringBuilder operators)
    {
        _text.Append(operators);
        return this;
    }

    /// <summary>Set the colour for fills and strokes, and how opaque they are.</summary>
    public DrawnContent Paint(byte red, byte green, byte blue, byte alpha, bool stroke)
    {
        foreach (var channel in (ReadOnlySpan<byte>)[red, green, blue])
        {
            AppendNumber(_text, channel / 255.0, 4);
            _text.Append(' ');
        }
        _text.Append(stroke ? "RG\n" : "rg\n");
        return Opacity(alpha);
    }

    public DrawnContent Opacity(byte alpha)
    {
        if (alpha == 255)
            return this;
        _alphas.Add(alpha);
        _text.Append(CultureInfo.InvariantCulture, $"/A{alpha} gs\n");
        return this;
    }

    public DrawnContent Font(int font)
    {
        _fonts.Add(font);
        _text.Append(CultureInfo.InvariantCulture, $"/F{font} 1 Tf\n");
        return this;
    }

    public DrawnContent Do(PdfReference xobject)
    {
        var index = _objects.IndexOf(xobject);
        if (index < 0)
        {
            index = _objects.Count;
            _objects.Add(xobject);
        }
        _text.Append(CultureInfo.InvariantCulture, $"/X{index} Do\n");
        return this;
    }

    public DrawnContent Group(DrawnContent content, double width, double height) =>
        Do(writer.Group(content, width, height));

    /// <summary>
    /// A number with at most <paramref name="decimals"/> decimals, spelled by <see cref="PdfNumberFormatter"/>.
    /// Drawn paths round first: a colour channel to four decimals, a coordinate to two, a matrix scale to six.
    /// A value that is not finite is written as 0, so the page still has a number.
    /// </summary>
    public static void AppendNumber(StringBuilder text, double value, int decimals)
    {
        value = Math.Round(value, decimals);
        if (value == 0 || !double.IsFinite(value))
        {
            text.Append('0');
            return;
        }
        text.Append(PdfNumberFormatter.Format(value));
    }

    internal PdfDictionary Resources()
    {
        var resources = new PdfDictionary();
        if (_fonts.Count > 0)
            resources["Font"] = new PdfDictionary(_fonts.Select(f => KeyValuePair.Create(new PdfName("F" + f), (PdfObject)writer.FontReference(f))));
        if (_alphas.Count > 0)
            resources["ExtGState"] = new PdfDictionary(_alphas.Select(a => KeyValuePair.Create(new PdfName("A" + a), (PdfObject)writer.Alpha(a))));
        if (_objects.Count > 0)
            resources["XObject"] = new PdfDictionary(_objects.Select((o, i) => KeyValuePair.Create(new PdfName("X" + i), (PdfObject)o)));
        return resources;
    }
}
