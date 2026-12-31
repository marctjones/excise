using Excise.Annotations;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.Canvas;
using SkiaSharp;
using static Excise.Rendering.Annotations.AnnotationPaints;
using static Excise.Rendering.Annotations.AnnotationTextLayout;
using static Excise.Rendering.Skia.SkiaColors;

namespace Excise.Rendering.Annotations;

/// <summary>Draws the window of an open popup, and the text of a FreeText that its form leaves out.</summary>
internal sealed class NotePainter
{
    private readonly PageCanvas _canvas;
    private readonly PdfDocument _document;
    private readonly RenderOptions _options;
    private readonly IAnnotationText _renderer;

    internal NotePainter(PageCanvas canvas, PdfDocument document, RenderOptions options, IAnnotationText renderer)
    {
        _canvas = canvas;
        _document = document;
        _options = options;
        _renderer = renderer;
    }

    /// <summary>
    /// An open /Popup with no appearance of its own (§12.5.6.14, #2507): a window at the
    /// popup's /Rect, in the parent's /C (yellow when none), with the parent's /T as its title
    /// and the parent's /Contents wrapped below. The spec leaves the window's look to the
    /// reader; this is excise's choice, as the icon is. Complex-script text is not drawn: this
    /// is plain Helvetica, and tofu is worse than an empty window (#1363).
    /// </summary>
    internal void RenderOpenPopupWindow(PdfAnnotation popup)
    {
        var parent = popup.RawDictionary.GetOptional("Parent") is { } parentRef
            ? _document.Resolve(parentRef) as PdfDictionary
            : null;
        if (parent == null)
            return; // a popup belongs to a markup annotation; alone it has nothing to show

        var r = popup.Rect.Normalize();
        var rect = new SKRect((float)r.Left, (float)r.Bottom, (float)r.Right, (float)r.Top);
        if (rect.Width < 4f || rect.Height < 4f)
            return;

        var fill = PopupWindowColor(parent);
        var ink = Darken(fill, 0.35f);
        using (var body = new SKPaint { IsAntialias = _options.AntiAlias, Style = SKPaintStyle.Fill, Color = fill })
            _canvas.DrawRect(rect, body);
        using (var outline = new SKPaint
        {
            IsAntialias = _options.AntiAlias,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1f,
            Color = Darken(fill, 0.6f),
        })
            _canvas.DrawRect(rect, outline);

        var title = WidgetField.TextOf(parent.GetOptional("T") is { } t ? _document.Resolve(t) : null);
        var contents = WidgetField.TextOf(parent.GetOptional("Contents") is { } c ? _document.Resolve(c) : null);
        var text = string.IsNullOrEmpty(title) ? contents : $"{title}\n{contents}";
        if (string.IsNullOrWhiteSpace(text))
            return;
        if (RequiresComplexShaping(text))
        {
            _options.Diagnostics?.Add("Open popup text not drawn: complex-script text needs the typesetter (#2507).");
            return;
        }

        var typeface = _renderer.PlainTypeface;
        if (typeface == null)
            return;
        const float fontSize = 10f, padding = 4f, lineHeight = fontSize * 1.25f;
        var textRect = new SKRect(rect.Left + padding, rect.Top + padding, rect.Right - padding, rect.Bottom - padding);
        if (textRect.Width < 2f || textRect.Height < lineHeight)
            return;

        using var font = new SKFont(typeface, fontSize) { Subpixel = true };
        using var paint = new SKPaint { IsAntialias = _options.AntiAlias, Color = ink };
        var lines = WrapPopupText(text, font, paint, textRect.Width);
        var maxLines = Math.Max(1, (int)(textRect.Height / lineHeight));

        _canvas.Save();
        try
        {
            _canvas.ClipRect(rect, SKClipOperation.Intersect, _options.AntiAlias);
            // Y up: textRect.Bottom is the window's visual top, and each line steps down.
            var baseline = BaselineForTopAlignedLineBox(textRect, typeface, fontSize, 0f);
            for (var i = 0; i < Math.Min(maxLines, lines.Count); i++)
            {
                _canvas.Save();
                _canvas.Translate(textRect.Left, baseline);
                _canvas.Scale(1f, -1f);
                if (!_options.OmitText)
                    _canvas.DrawText(lines[i], 0, 0, font, paint);
                _canvas.Restore();
                baseline -= lineHeight;
            }
        }
        finally
        {
            _canvas.Restore();
        }
    }

    /// <summary>
    /// The text of a FreeText that the standard fonts can't write (<see cref="AnnotationLook.TextLeftOut"/>),
    /// over the box its form draws. A script that needs shaping (Arabic joining, Hebrew and Arabic RTL, Indic
    /// reordering) goes to the typesetter (#1363), which draws nothing without a font that covers it: an empty
    /// box reads as "an annotation is here", tofu as "this document is corrupt". The rest (Latin Extended,
    /// Greek, Cyrillic, CJK) takes any face that has it (#1381), a line at a time.
    /// </summary>
    internal void RenderTextLeftOut(PdfAnnotation note, SKRect rect, string text)
    {
        // On the whole text, so a Latin first line over an Arabic second one is typeset as one block.
        if (RequiresComplexShaping(text))
        {
            _renderer.DrawShapedNote(note, rect, text);
            return;
        }
        if (_renderer.PlainTypeface is not { } typeface)
            return;
        var stated = note.RawDictionary.ResolveString(_document, "DA") ?? "";
        var size = PdfField.ParseDefaultAppearanceFontSize(stated) is { } given ? (float)given : (float)AnnotationLook.DefaultTextSize;
        using var font = new SKFont(typeface, size) { Subpixel = true };
        using var paint = new SKPaint();
        var top = rect.Bottom; // Y up
        foreach (var line in WrapPopupText(text, font, paint, rect.Width - 4f))
        {
            if (top <= rect.Top)
                break;
            if (line.Length > 0)
                _renderer.DrawNoteLine(note, new SKRect(rect.Left, rect.Top, rect.Right, top), line);
            top -= size * 1.2f;
        }
    }

    private SKColor PopupWindowColor(PdfDictionary parent)
    {
        if (parent.ResolveArray(_document, "C") is { Count: 3 } c)
        {
            static double At(PdfArray a, int i) => a[i] switch
            {
                PdfInteger n => n.Value,
                PdfReal d => d.Value,
                _ => 1,
            };
            return RgbToColor(At(c, 0), At(c, 1), At(c, 2));
        }
        return new SKColor(0xFF, 0xF5, 0x9D);
    }

    /// <summary>Greedy word wrap honouring the text's own line breaks (§7.9.7: CR, LF or CRLF).</summary>
    private static List<string> WrapPopupText(string text, SKFont font, SKPaint paint, float maxWidth)
    {
        var lines = new List<string>();
        foreach (var rawLine in text.Replace("\r\n", "\n").Split('\r', '\n'))
        {
            var current = string.Empty;
            foreach (var word in rawLine.Split(' '))
            {
                var candidate = current.Length == 0 ? word : $"{current} {word}";
                if (current.Length > 0 && font.MeasureText(candidate, paint) > maxWidth)
                {
                    lines.Add(current);
                    current = word;
                }
                else
                {
                    current = candidate;
                }
            }
            lines.Add(current);
        }
        return lines;
    }
}
