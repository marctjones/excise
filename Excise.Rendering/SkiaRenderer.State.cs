using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Graphics state for rendering.
/// </summary>
internal class GraphicsState
{
    public SKColor FillColor { get; set; } = SKColors.Black;
    public SKColor StrokeColor { get; set; } = SKColors.Black;
    public DeviceCmykColor? FillDeviceCmyk { get; set; } = new(0, 0, 0, 1);
    public DeviceCmykColor? StrokeDeviceCmyk { get; set; } = new(0, 0, 0, 1);
    public double LineWidth { get; set; } = 1;
    public float FillAlpha { get; set; } = 1.0f;
    public float StrokeAlpha { get; set; } = 1.0f;
    public int LineCap { get; set; } = 0;  // 0=Butt, 1=Round, 2=Square
    public int LineJoin { get; set; } = 0; // 0=Miter, 1=Round, 2=Bevel
    public float MiterLimit { get; set; } = 10.0f;
    public string FillColorSpace { get; set; } = "DeviceGray";
    public string StrokeColorSpace { get; set; } = "DeviceGray";
    public string? FillPatternName { get; set; }

    /// <summary>
    /// The pattern selected by <c>SCN</c> under a <c>/Pattern</c> stroking colour space
    /// (§8.7.3.1), or null for a plain stroke colour. <see cref="StrokeColor"/> then holds
    /// the tint of an uncoloured pattern (#2229).
    /// </summary>
    public string? StrokePatternName { get; set; }

    /// <summary>
    /// §8.7.2: pattern space maps to the default coordinate space of the content stream
    /// the pattern is selected in. For the page that is the space <see cref="CurrentTransform"/>
    /// starts from (identity); for a form XObject it is the form's space when it is painted,
    /// the CTM at <c>Do</c> times the form's <c>/Matrix</c>. Set on form entry; restored with
    /// the rest of the state when the form returns.
    /// </summary>
    public SKMatrix ContentStreamBase { get; set; } = SKMatrix.Identity;

    /// <summary>
    /// <see cref="ContentStreamBase"/> captured when <c>scn</c> / <c>SCN</c> selected
    /// <see cref="FillPatternName"/> / <see cref="StrokePatternName"/>, so a pattern selected
    /// on the page and painted inside a form keeps page space, as mutool, Ghostscript and
    /// pdftocairo draw it.
    /// </summary>
    public SKMatrix FillPatternBase { get; set; } = SKMatrix.Identity;
    public SKMatrix StrokePatternBase { get; set; } = SKMatrix.Identity;

    /// <summary>
    /// The state the content stream now executing started from: the page's initial state,
    /// a form's state on entry, a tiling cell's starting state. Null where no stream entry
    /// was recorded (a Type 3 glyph keeps its invoker's).
    /// </summary>
    public ContentStreamEntry? StreamEntry { get; set; }

    /// <summary>
    /// <see cref="StreamEntry"/> captured when <c>scn</c> / <c>SCN</c> selected the pattern:
    /// §8.7.3.3 paints a tiling cell from the state at the start of the stream that selected
    /// it, not the state at the paint (#2423).
    /// </summary>
    public ContentStreamEntry? FillPatternEntry { get; set; }
    public ContentStreamEntry? StrokePatternEntry { get; set; }

    /// <summary>
    /// Rendering intent (§8.6.5.8), read through the same
    /// <see cref="Excise.Core.ColorSpaces.PdfRenderingIntents.FromName"/> the content-stream
    /// walker uses. The default is the §8.4.1 initial value, RelativeColorimetric (#2224).
    /// </summary>
    public Excise.Core.ColorSpaces.PdfRenderingIntent RenderingIntent { get; set; }

    /// <summary>
    /// The <c>sc</c>/<c>scn</c> operands behind <see cref="FillColor"/> and
    /// <see cref="StrokeColor"/>, so a later <c>ri</c> or <c>/RI</c> can convert the
    /// same colour again: the intent in force when the path is painted applies, not
    /// the one in force when the colour was set (#2224). Null for a colour that no
    /// intent can change.
    /// </summary>
    public ColorOperandSource? FillColorSource { get; set; }
    public ColorOperandSource? StrokeColorSource { get; set; }

    /// <summary>
    /// Set while the content stream of an UNCOLOURED (PaintType 2) tiling
    /// pattern is executing. ISO 32000-2 §8.7.3.3: "The pattern's content
    /// stream shall not explicitly specify any colours" — the colour comes
    /// from the operands of the <c>scn</c> that selected the pattern, in the
    /// Pattern space's underlying colour space. Real producers violate that
    /// "shall not" anyway (veraPDF 6-2-4-3-t02-pass-d sets
    /// <c>/DeviceCMYK cs 0.6875 0.765625 0.8671875 0 sc</c> inside the cell),
    /// so a reader that honours those operators paints the pattern's own
    /// colour instead of the tint. Ghostscript and mutool both ignore them;
    /// excise and pdftocairo did not, which is what made that page render
    /// brown where the tint says cyan (#1373).
    ///
    /// Lives on the graphics state rather than on the render context so it
    /// survives the cell content's own <c>q</c>/<c>Q</c> (Clone copies it),
    /// reaches the child context that records a repeated cell
    /// (<c>RenderRepeatedComposedTilingPatternCell</c> clones this state),
    /// and clears itself when <c>RenderTilingPattern</c> restores the state
    /// it saved before entering the pattern.
    /// </summary>
    public bool SuppressColorOperators { get; set; }
    // Overprint control (ISO 32000-1 §8.6.7, ExtGState /OP, /op, /OPM — #634).
    // OP gates strokes, op gates fills; OPM 1 ("nonzero overprint mode") makes
    // a zero DeviceCMYK source component leave that colorant of the backdrop
    // unchanged instead of painting 0. Defaults per Table 58: both flags
    // false, OPM 0.
    public bool StrokeOverprint { get; set; }
    public bool FillOverprint { get; set; }
    public int OverprintMode { get; set; }
    public SKBlendMode BlendMode { get; set; } = SKBlendMode.SrcOver;
    public Excise.Core.Primitives.PdfObject? SoftMask { get; set; }

    /// <summary>
    /// The canvas's total (device) matrix when the <c>gs</c> that set
    /// <see cref="SoftMask"/> executed. §11.6.5.1: a soft mask's group is
    /// interpreted in the CTM in force at <c>gs</c> time, not at paint time.
    /// Null when no mask is set. Only meaningful in the context named by
    /// <see cref="SoftMaskOwner"/> — a child context's canvas has a different
    /// device origin. Read by the DeviceCMYK group path (#1395) and the Skia
    /// soft-mask path (#2172).
    /// </summary>
    public SKMatrix? SoftMaskDeviceMatrix { get; set; }

    /// <summary>
    /// <see cref="CurrentTransform"/> when the <c>gs</c> that set
    /// <see cref="SoftMask"/> executed: the user space the mask group is drawn
    /// in (§11.6.5.1), in the same page-default terms as
    /// <see cref="CurrentTransform"/>. A mask group rendered in gs-time space
    /// needs this as its CTM, or anything that reads the CTM (pattern space,
    /// #2247) disagrees with the canvas whenever a <c>cm</c> follows the
    /// <c>gs</c>. Set and cleared with <see cref="SoftMaskDeviceMatrix"/>.
    /// </summary>
    public SKMatrix? SoftMaskUserTransform { get; set; }

    /// <summary>The render context whose canvas <see cref="SoftMaskDeviceMatrix"/> was captured from.</summary>
    public object? SoftMaskOwner { get; set; }

    /// <summary>
    /// Clear the soft mask together with the gs-time CTM it was captured
    /// under, so a later mask can never pick up a stale matrix.
    /// </summary>
    public void ClearSoftMask()
    {
        SoftMask = null;
        SoftMaskDeviceMatrix = null;
        SoftMaskUserTransform = null;
        SoftMaskOwner = null;
    }

    public SKMatrix CurrentTransform { get; set; } = new(1, 0, 0, 0, 1, 0, 0, 0, 1);

    // Dash pattern (PDF `d` operator): intervals in user-space units and a phase
    // offset. Null/empty means a solid line. ISO 32000-1 §8.4.3.6.
    public float[]? DashArray { get; set; }
    public float DashPhase { get; set; }

    /// <summary>
    /// The §8.4.1 Table 52 text parameters captured by the <c>q</c> that pushed
    /// this state, restored by the matching <c>Q</c> (#986). Null on a state
    /// that was never pushed by <c>q</c> (the initial state, and the states the
    /// nested-stream sites clone by hand).
    /// </summary>
    public TextParameterSnapshot? SavedTextParameters { get; set; }

    public GraphicsState Clone()
    {
        return new GraphicsState
        {
            FillColor = FillColor,
            StrokeColor = StrokeColor,
            FillDeviceCmyk = FillDeviceCmyk,
            StrokeDeviceCmyk = StrokeDeviceCmyk,
            LineWidth = LineWidth,
            FillAlpha = FillAlpha,
            StrokeAlpha = StrokeAlpha,
            LineCap = LineCap,
            LineJoin = LineJoin,
            MiterLimit = MiterLimit,
            FillColorSpace = FillColorSpace,
            StrokeColorSpace = StrokeColorSpace,
            FillPatternName = FillPatternName,
            StrokePatternName = StrokePatternName,
            ContentStreamBase = ContentStreamBase,
            FillPatternBase = FillPatternBase,
            StrokePatternBase = StrokePatternBase,
            StreamEntry = StreamEntry,
            FillPatternEntry = FillPatternEntry,
            StrokePatternEntry = StrokePatternEntry,
            RenderingIntent = RenderingIntent,
            FillColorSource = FillColorSource,
            StrokeColorSource = StrokeColorSource,
            SuppressColorOperators = SuppressColorOperators,
            StrokeOverprint = StrokeOverprint,
            FillOverprint = FillOverprint,
            OverprintMode = OverprintMode,
            BlendMode = BlendMode,
            CurrentTransform = CurrentTransform,
            DashArray = DashArray,            // replaced wholesale by `d`, never mutated in place -> safe to share
            DashPhase = DashPhase,
            SoftMask = SoftMask,
            SoftMaskDeviceMatrix = SoftMaskDeviceMatrix,
            SoftMaskUserTransform = SoftMaskUserTransform,
            SoftMaskOwner = SoftMaskOwner,
            SavedTextParameters = SavedTextParameters,
        };
    }
}

/// <summary>
/// The graphics state and Table 52 text parameters a content stream started from
/// (<see cref="GraphicsState.StreamEntry"/>). <see cref="State"/> is a frozen copy: nothing
/// executes on it, and it holds no entries of its own.
/// </summary>
internal sealed record ContentStreamEntry(GraphicsState State, TextParameterSnapshot Text);

/// <summary>
/// The operands of a colour-setting operator, the colour space name they were read in, and
/// the colour they produced. A re-conversion applies only while the state still holds that
/// colour in that space, so a later <c>rg</c> or <c>cs</c> is never overwritten (#2224).
/// </summary>
internal sealed record ColorOperandSource(string ColorSpace, IReadOnlyList<Excise.Core.Primitives.PdfObject> Operands, SKColor Produced);

/// <summary>
/// The §8.4.1 Table 52 text parameters — <c>Tf</c> (font and size), <c>Tc</c>,
/// <c>Tw</c>, <c>Tz</c>, <c>TL</c>, <c>Ts</c>, <c>Tr</c> — plus the resolved
/// font <c>Tf</c> derived from the font dictionary. Table 52 puts these in the
/// GRAPHICS state, so <c>q</c> saves them and <c>Q</c> restores them (#986).
///
/// <para>The resolved font travels with the name and size for the reason
/// <see cref="Excise.Core.Content.ContentStreamWalker"/>'s own snapshot gives
/// (#983): restoring the NAME alone would leave the renderer reporting "F1 @
/// 12" while drawing glyphs out of the bracketed font's typeface, widths and
/// encoding — a worse failure than not restoring at all. It is an
/// immutable-per-<c>Tf</c> reference, so this is a pointer copy and no font
/// re-resolution happens on restore.</para>
///
/// <para>The text MATRIX and line matrix are deliberately ABSENT. They are
/// §9.4.1 text-OBJECT state, not Table 52 graphics state: <c>BT</c> resets
/// them, and a <c>q</c>/<c>Q</c> pair that appears inside a text object (which
/// §8.2 does not permit, but real producers emit) leaves the pen where it is in
/// mupdf and poppler. Ghostscript rewinds it, so this is a measured 2-1 split
/// between reference implementations on a construct the spec disallows, not a
/// unanimous reading — see
/// <c>GraphicsStateTextParameterRenderingTests.QQ_InsideATextObject_DoesNotRewindThePen</c>.</para>
/// </summary>
internal readonly record struct TextParameterSnapshot(
    string FontName,
    float FontSize,
    float CharSpacing,
    float WordSpacing,
    float HorizontalScale,
    float TextLeading,
    float TextRise,
    int RenderMode,
    Fonts.ResolvedRenderFont? Font);

/// <summary>
/// Text state for rendering text operators.
/// </summary>
internal class TextState
{
    public string FontName { get; set; } = "";
    public float FontSize { get; set; } = 12;
    public float CharSpacing { get; set; } = 0;
    public float WordSpacing { get; set; } = 0;
    public float HorizontalScale { get; set; } = 100;
    public float TextLeading { get; set; } = 0;
    public float TextRise { get; set; } = 0;
    public int RenderMode { get; set; } = 0; // 0 = fill, 1 = stroke, 2 = fill+stroke

    // Text matrix components (Tm operator sets this)
    public float TextMatrixA { get; set; } = 1;
    public float TextMatrixB { get; set; } = 0;
    public float TextMatrixC { get; set; } = 0;
    public float TextMatrixD { get; set; } = 1;
    public float TextMatrixE { get; set; } = 0; // X position
    public float TextMatrixF { get; set; } = 0; // Y position

    // Line matrix (start of current line)
    public float LineMatrixE { get; set; } = 0;
    public float LineMatrixF { get; set; } = 0;

    public void Reset()
    {
        TextMatrixA = 1;
        TextMatrixB = 0;
        TextMatrixC = 0;
        TextMatrixD = 1;
        TextMatrixE = 0;
        TextMatrixF = 0;
        LineMatrixE = 0;
        LineMatrixF = 0;
    }

    public TextState Clone()
    {
        return new TextState
        {
            FontName = FontName,
            FontSize = FontSize,
            CharSpacing = CharSpacing,
            WordSpacing = WordSpacing,
            HorizontalScale = HorizontalScale,
            TextLeading = TextLeading,
            TextRise = TextRise,
            RenderMode = RenderMode,
            TextMatrixA = TextMatrixA,
            TextMatrixB = TextMatrixB,
            TextMatrixC = TextMatrixC,
            TextMatrixD = TextMatrixD,
            TextMatrixE = TextMatrixE,
            TextMatrixF = TextMatrixF,
            LineMatrixE = LineMatrixE,
            LineMatrixF = LineMatrixF
        };
    }
}
