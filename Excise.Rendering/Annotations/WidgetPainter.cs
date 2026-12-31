using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.Canvas;
using SkiaSharp;
using static Excise.Rendering.Annotations.AnnotationPaints;

namespace Excise.Rendering.Annotations;

/// <summary>
/// Draws a form field that has no appearance of its own. What it draws, and when, was measured against
/// other readers. <c>FieldAppearanceRegenerator</c> follows other rules on purpose: it writes the
/// appearance of a field excise filled.
/// </summary>
internal sealed class WidgetPainter
{
    private readonly PageCanvas _canvas;
    private readonly PdfDocument _document;
    private readonly RenderOptions _options;
    private readonly IAnnotationText _text;

    internal WidgetPainter(PageCanvas canvas, PdfDocument document, RenderOptions options, IAnnotationText text)
    {
        _canvas = canvas;
        _document = document;
        _options = options;
        _text = text;
    }

    /// <summary>
    /// VIEWER CHROME, never page content (#1021). A translucent tint over a
    /// form field's <c>/Rect</c> so a user can see what is fillable.
    /// </summary>
    /// <remarks>
    /// Translucent and drawn UNDER the field's own appearance, so a filled
    /// value stays legible — the point is to show where the fields ARE, not to
    /// repaint them. Nothing in the file asks for this, which is exactly why it
    /// is off by default and must never be enabled on an export path.
    /// </remarks>
    internal void DrawFieldHighlight(PdfAnnotation annot)
    {
        // PDF-space coordinates: the canvas already carries the page transform,
        // which is why the default appearances draw with raw /Rect values too.
        var rect = ToRect(annot.Rect);
        if (rect.Width <= 0 || rect.Height <= 0) return;

        using var paint = new SKPaint
        {
            IsAntialias = _options.AntiAlias,
            Style = SKPaintStyle.Fill,
            // Acrobat's field highlight is a pale blue at low opacity.
            Color = new SKColor(0x33, 0x66, 0xCC, 0x30),
        };
        _canvas.DrawRect(rect, paint);
    }

    /// <summary>
    /// Render a default appearance for a Widget annotation that lacks
    /// <c>/AP</c>. Two distinct cases:
    ///
    /// <list type="number">
    /// <item><b>Signature widgets (<c>/FT /Sig</c>) with no <c>/MK</c>:</b>
    ///   nothing. #885 drew a blue "sign here" placeholder border on the
    ///   whole /Rect; #1005 measured it and removed it. Of the three engines
    ///   that vote on a Widget row (pdfbox and pdfium abstain structurally),
    ///   poppler and Ghostscript draw NOTHING for an unsigned /FT /Sig, and
    ///   the one that draws — mutool — draws a 23x5 mark in the field's
    ///   top-left corner, not a border. So the placeholder both elected an
    ///   outlier and drew something the outlier does not draw. A signature
    ///   field with /MK styling still gets that styling, by the rule below.
    ///   If the GUI wants unsigned fields flagged, that is an editor overlay,
    ///   not ink in the rendered page.</item>
    /// <item><b>Other widgets (<c>/Tx</c>, <c>/Btn</c>, <c>/Ch</c>) with
    ///   <c>/MK</c> styling:</b> render background and/or border using
    ///   the explicitly-supplied colors. Skip when no /MK is set —
    ///   text fields in unfilled forms (IRS-1040, passport renewals,
    ///   etc.) are intentionally invisible at print time and adding
    ///   our own borders here makes excise's output diverge from mutool
    ///   by ~10% on real-world form PDFs.</item>
    /// <item><b>Checkboxes whose <c>/AS</c> is on:</b> a check mark, and no
    ///   box (#972). See the measurement table at the call site — the
    ///   chrome half of this rule and the check-mark half were confused
    ///   for each other once and the comment there says how.</item>
    /// </list>
    /// </summary>
    internal void RenderWidgetDefault(PdfAnnotation annot, SKRect rect)
    {
        var field = new WidgetField(_document, annot.RawDictionary);
        var mk = annot.RawDictionary.GetOptional("MK") is { } mkObj
            ? _document.Resolve(mkObj) as PdfDictionary
            : null;

        var bgColor = mk != null ? ColorFromArray(_document, mk.GetOptional("BG")) : null;
        var bcColor = mk != null ? ColorFromArray(_document, mk.GetOptional("BC")) : null;
        bool hasExplicitStyle = bgColor.HasValue || bcColor.HasValue;

        if (hasExplicitStyle)
        {
            float borderWidth = (float)(annot.BorderWidth ?? 1.0);
            _canvas.Save();
            try
            {
                using var paint = new SKPaint { IsAntialias = _options.AntiAlias };

                if (bgColor.HasValue)
                {
                    paint.Style = SKPaintStyle.Fill;
                    paint.Color = bgColor.Value;
                    _canvas.DrawRect(rect, paint);
                }

                // Border: ONLY when /MK /BC states one. A /MK that sets a
                // background and no border colour used to get the same
                // invented medium-blue stroke the signature placeholder got,
                // and it is invented for the same reason: measured at 72 dpi
                // on /MK << /BG [1 1 0] >> alone (row widget.mk.bg-only),
                // mutool, pdftocairo, pdftoppm and Ghostscript each ink
                // exactly the 50x50 fill and no border at all.
                if (bcColor.HasValue)
                {
                    paint.Style = SKPaintStyle.Stroke;
                    paint.StrokeWidth = borderWidth;
                    paint.Color = bcColor.Value;
                    _canvas.DrawRect(rect, paint);
                }
            }
            finally
            {
                _canvas.Restore();
            }
        }

        // WHAT A /FT /Btn WITH NO /AP GETS (#972), and what the previous
        // answer got wrong.
        //
        // This block used to draw an unconditional blue BOX for every button,
        // justified by "measured on pdf.js checkbox_no_appearance.pdf — mutool
        // 233 inked px, pdftocairo 229, excise 0". The measurement was real and
        // the conclusion drawn from it was not: those 233/229 pixels are a
        // CHECK MARK, not a box. Neither renderer draws any box at all. So
        // excise ended up inking a rectangle nobody else draws while still
        // missing the only thing they do draw — the majority-scored corpus gate
        // (#932) reads that as 12 tiles missing and 50 tiles invented.
        //
        // Re-measured at 72 dpi over one synthesized /FT /Btn widget per case,
        // /Rect [50 50 100 100], no /AP anywhere (inked px; Ghostscript draws
        // nothing in any of these and is omitted):
        //
        //   case                      mutool  pdftocairo  pdftoppm
        //   /AS on   (V=Yes AS=Yes)      322         320       320   <- a check
        //   /AS off  (V=Off AS=Off)        0           0         0
        //   /V on but NO /AS               0           0         0
        //   pushbutton (Ff bit 17)         0           0         0
        //   radio on   (Ff bit 16)       468           0         0
        //
        // Three rules follow, and each is what a MAJORITY does:
        //   * an ON checkbox draws a check mark — corroborated 3/3;
        //   * an OFF checkbox draws NOTHING, no box — corroborated 3/3;
        //   * the state comes from /AS ALONE. A /V of /Yes with no /AS draws
        //     nothing anywhere, which matches the normal-appearance policy
        //     already refuses to guess a state.
        // Radio is deliberately NOT implemented: one renderer of three draws a
        // dot and the other two draw nothing, so implementing it means electing
        // an outlier — the #875 trap that #889 exists to avoid. Filed
        // separately. A pushbutton without a caption stays blank; its caption
        // (/MK /CA) is drawn, as MuPDF and Poppler do.
        //
        // The /MK chrome above is unchanged and still applies to a button that
        // carries one (mutool honours /MK here; Poppler ignores it and draws
        // only the check).
        //
        // A /FT /Sig with no /MK gets NOTHING (#1005). It used to reach the
        // block above through an `isSignature ||`, which stroked a blue
        // placeholder rectangle over the whole /Rect on the strength of one
        // engine of three — and that engine draws a 23x5 corner mark, not a
        // border. Row widget.sig.unsigned in the policy table carries the
        // measurement; #885's "sign here" rationale is reversed there.
        if (field.IsCheckBox && field.IsOn)
            DrawSynthesizedCheckMark(rect);

        // Text fields with a value /V should render the value even
        // without /AP — common in unflattened filled forms (Acrobat,
        // Foxit and mutool all do this). It is drawn after the background.
        if (field.TextValue is { Length: > 0 } value)
            _text.DrawFieldValue(rect, value, field.DefaultAppearance, field.Quadding);

        // A push button's caption is its label (Table 192), always centred.
        if (field.Caption is { Length: > 0 } caption)
            _text.DrawFieldValue(rect, caption, field.DefaultAppearance, quadding: 1);

        // A list box with no appearance shows its options (#2801). A combo box
        // shows only its value, which the text-field path already draws when it can.
        if (field.IsListBox && field.ListBox() is { } rows)
            _text.DrawListBox(rect, rows);
    }

    /// <summary>Adds the rows of a list box whose own drawing leaves them to the reader.</summary>
    internal void DrawRowsLeftToReader(PdfAnnotation annot, PdfStream drawing)
    {
        var field = new WidgetField(_document, annot.RawDictionary);
        if (field.LeavesRowsToReader(drawing) && field.ListBox() is { } rows)
            _text.DrawListBox(ToRect(annot.Rect), rows);
    }

    /// <summary>
    /// The check mark an ON checkbox with no <c>/AP</c> gets. Drawn as a
    /// stroked polyline rather than a ZapfDingbats glyph so it does not depend
    /// on a font being installed — the shape is what the oracles agree on, and
    /// their own two check marks differ from each other by 5 px vertically
    /// (mutool's bbox on the reference fixture is (58,105)-(91,140),
    /// pdftocairo's (58,110)-(91,145) over the same (50,100)-(100,150) rect).
    /// This aims at the middle of that, not at either one: excise is not
    /// chasing pixel parity, only drawing the mark the majority draws where
    /// they draw it.
    /// </summary>
    private void DrawSynthesizedCheckMark(SKRect rect)
    {
        float side = Math.Min(rect.Width, rect.Height);
        if (side <= 0) return;

        // Both oracles inset the glyph to about two thirds of the box.
        float inset = side * 0.19f;
        var box = new SKRect(
            rect.Left + inset, rect.Top + inset,
            rect.Right - inset, rect.Bottom - inset);

        // `box` is in PDF space (Y UP, see AnnotationPaints.ToRect), so
        // box.Top is the visually LOWER edge. Building the polyline in screen
        // sense here draws a caret instead of a tick, which is exactly what
        // the first version of this did.
        using var path = new SKPath();
        path.MoveTo(box.Left, box.Bottom - box.Height * 0.55f);
        path.LineTo(box.Left + box.Width * 0.35f, box.Top);
        path.LineTo(box.Right, box.Bottom);

        using var paint = new SKPaint
        {
            IsAntialias = _options.AntiAlias,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1f, side * 0.11f),
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            Color = SKColors.Black,
        };
        _canvas.DrawPath(path, paint);
    }
}
