using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Rendering.Paper;
using SkiaSharp;
using static Excise.Rendering.Annotations.AnnotationPaints;
using static Excise.Rendering.Annotations.AnnotationTextLayout;
using static Excise.Rendering.RenderContext;

namespace Excise.Rendering.Annotations;

/// <summary>Draws a sticky note's icon, and the window of an open popup.</summary>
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
    /// The note icon a /Text annotation with no /AP draws (§12.5.6.4): a small sheet of note
    /// paper with a folded corner and ruled lines, in the note's /C colour (yellow when it has
    /// none), <see cref="PdfAnnotation.TextIconSize"/> points square at
    /// the top-left of its /Rect. The note's text is read in the card the icon opens (#2455,
    /// Marc's choice; it replaced #1794's always-open card). The spec names the icon and says
    /// nothing about its artwork, so every /Name draws this one, as before.
    /// </summary>
    /// <remarks>
    /// §12.5.6.4 has a /Text behave as NoZoom and NoRotate: the renderer
    /// keeps the icon upright and, on screen, at its 100 % size (#2505).
    /// </remarks>
    internal void RenderStickyNoteDefault(PdfAnnotation annot)
    {
        var r = annot.Rect.Normalize();
        const float size = (float)PdfAnnotation.TextIconSize;
        float left = (float)r.Left, top = (float)r.Top;

        _canvas.Save();
        try
        {
            // Y up: the icon runs from (left, top - size) to (left + size, top).
            var fill = annot.Color is { } c
                ? ToColor(c)
                : new SKColor(0xFF, 0xE0, 0x66);
            var ink = Darken(fill, 0.45f);
            float fold = size * 0.3f;
            float bottom = top - size, right = left + size;

            using var sheet = new SKPath();
            sheet.MoveTo(left, top);
            sheet.LineTo(right - fold, top);
            sheet.LineTo(right, top - fold);
            sheet.LineTo(right, bottom);
            sheet.LineTo(left, bottom);
            sheet.Close();
            using (var body = new SKPaint { IsAntialias = _options.AntiAlias, Style = SKPaintStyle.Fill, Color = fill })
                _canvas.DrawPath(sheet, body);

            using var stroke = new SKPaint
            {
                IsAntialias = _options.AntiAlias,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = size * 0.06f,
                Color = ink,
                StrokeJoin = SKStrokeJoin.Round,
            };
            _canvas.DrawPath(sheet, stroke);

            using (var corner = new SKPath())
            {
                corner.MoveTo(right - fold, top);
                corner.LineTo(right - fold, top - fold);
                corner.LineTo(right, top - fold);
                _canvas.DrawPath(corner, stroke);
            }

            for (var i = 0; i < 3; i++)
            {
                var y = top - size * (0.45f + 0.17f * i);
                _canvas.DrawLine(left + size * 0.2f, y, right - size * 0.2f, y, stroke);
            }
        }
        finally
        {
            _canvas.Restore();
        }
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

    private SKColor PopupWindowColor(PdfDictionary parent)
    {
        if (parent.GetOptional("C") is { } colour && _document.Resolve(colour) is PdfArray { Count: 3 } c)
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
