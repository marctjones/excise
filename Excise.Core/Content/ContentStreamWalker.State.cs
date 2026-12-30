using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Threading;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Parsing;

namespace Excise.Core.Content;

partial class ContentStreamWalker
{
    /// <summary>The §9.3 text state parameters (Table 103); see <see cref="TextParameters"/>.</summary>
    internal readonly record struct TextParameterValues(
        double FontSize,
        double CharSpacing,
        double WordSpacing,
        double HorizontalScaling,
        double Leading,
        double Rise,
        int RenderMode);

    /// <summary>
    /// Graphics state (§8.4.1 Table 52), including the text parameters that
    /// <c>q</c>/<c>Q</c> save and restore (#983).
    /// </summary>
    internal sealed class GraphicsState
    {
        public double Ctm_a = 1, Ctm_b, Ctm_c, Ctm_d = 1, Ctm_e, Ctm_f;

        // Line state (§8.4.3 table 57)
        public double LineWidth = 1;
        public int LineCap;
        public int LineJoin;
        public double MiterLimit = 10;

        /// <summary>The dash array of <c>d</c> or ExtGState /D, null for a solid line (§8.4.3.6). Replaced whole, never changed in place.</summary>
        public double[]? DashArray;
        public double DashPhase;

        // Transparency (§11.3 table 128)
        public double FillAlpha = 1.0;
        public double StrokeAlpha = 1.0;
        public string BlendMode = "Normal";
        public bool HasSoftMask;
        public SoftMaskSetting? SoftMask;
        public bool AlphaIsShape;

        // Overprint (§8.6.7, Table 58 /OP /op /OPM).
        public bool StrokeOverprint;
        public bool FillOverprint;
        public int OverprintMode;
        public bool StrokeAdjustment;

        /// <summary>ExtGState /TR2 or /TR (ISO 32000-1 §10.4), resolved; null when colours stay as they are.</summary>
        public PdfObject? TransferFunction;

        // Rendering intent (§8.6.5.8); the enum's zero value is the initial RelativeColorimetric.
        public ColorSpaces.PdfRenderingIntent RenderingIntent;

        // Colour as the stream set it (#2386 step 6e); converting it is the consumer's job.
        public ColorSetting FillColor = ColorSetting.Initial;
        public ColorSetting StrokeColor = ColorSetting.Initial;

        // Pending clipping operator queued by W / W*; consumed at the next path-painting op.
        public string? PendingClip;

        // The clipping path (§8.5.4), null for the whole page; #2386 step 6g.
        public ClipSetting? Clip;

        // The §8.4.1 Table 52 text-state parameters as of the `q` that pushed
        // this state; null on the live state, which never needs one. #983.
        public TextStateSnapshot? SavedTextState;

        // The state the content stream being walked began with: its CTM is the
        // stream's default coordinate space (§8.7.2), and a tiling cell drawn
        // from a pattern selected in this stream starts from it (§8.7.3.3).
        public StreamEntry? Entry;

        // §8.7.3.1: the pattern scn/SCN selected, and the Entry of the stream
        // that selected it. A colour operator that is not a pattern clears it.
        public string? FillPatternName;
        public string? StrokePatternName;
        public StreamEntry? FillPatternEntry;
        public StreamEntry? StrokePatternEntry;

        // Inside a Type 3 glyph procedure (§9.6.5), and whether colour
        // operators are ignored there: after d1, or anywhere inside an
        // uncoloured (PaintType 2) tiling cell (§8.7.3.3).
        public bool InType3Glyph;
        public bool ColorLocked;

        public void MultiplyCtm(double a, double b, double c, double d, double e, double f)
        {
            var na = a * Ctm_a + b * Ctm_c;
            var nb = a * Ctm_b + b * Ctm_d;
            var nc = c * Ctm_a + d * Ctm_c;
            var nd = c * Ctm_b + d * Ctm_d;
            var ne = e * Ctm_a + f * Ctm_c + Ctm_e;
            var nf = e * Ctm_b + f * Ctm_d + Ctm_f;

            Ctm_a = na; Ctm_b = nb; Ctm_c = nc;
            Ctm_d = nd; Ctm_e = ne; Ctm_f = nf;
        }

        public GraphicsState Clone()
        {
            var copy = new GraphicsState();
            copy.CopyFrom(this);
            return copy;
        }

        /// <summary>Become a copy of <paramref name="other"/>, as <see cref="Clone"/> makes one.</summary>
        public void CopyFrom(GraphicsState other)
        {
            Ctm_a = other.Ctm_a;
            Ctm_b = other.Ctm_b;
            Ctm_c = other.Ctm_c;
            Ctm_d = other.Ctm_d;
            Ctm_e = other.Ctm_e;
            Ctm_f = other.Ctm_f;
            LineWidth = other.LineWidth;
            LineCap = other.LineCap;
            LineJoin = other.LineJoin;
            MiterLimit = other.MiterLimit;
            DashArray = other.DashArray;
            DashPhase = other.DashPhase;
            FillAlpha = other.FillAlpha;
            StrokeAlpha = other.StrokeAlpha;
            BlendMode = other.BlendMode;
            HasSoftMask = other.HasSoftMask;
            SoftMask = other.SoftMask;
            AlphaIsShape = other.AlphaIsShape;
            StrokeOverprint = other.StrokeOverprint;
            FillOverprint = other.FillOverprint;
            OverprintMode = other.OverprintMode;
            StrokeAdjustment = other.StrokeAdjustment;
            TransferFunction = other.TransferFunction;
            RenderingIntent = other.RenderingIntent;
            FillColor = other.FillColor;
            StrokeColor = other.StrokeColor;
            PendingClip = other.PendingClip;
            Clip = other.Clip;
            Entry = other.Entry;
            FillPatternName = other.FillPatternName;
            StrokePatternName = other.StrokePatternName;
            FillPatternEntry = other.FillPatternEntry;
            StrokePatternEntry = other.StrokePatternEntry;
            InType3Glyph = other.InType3Glyph;
            ColorLocked = other.ColorLocked;
            SavedTextState = null;
        }

        public ContentTransform CtmTransform => new(Ctm_a, Ctm_b, Ctm_c, Ctm_d, Ctm_e, Ctm_f);

        public void SetCtm(ContentTransform m)
        {
            Ctm_a = m.A; Ctm_b = m.B; Ctm_c = m.C;
            Ctm_d = m.D; Ctm_e = m.E; Ctm_f = m.F;
        }
    }

    /// <summary>A frozen copy of the graphics and text state a content stream began with.</summary>
    internal sealed class StreamEntry
    {
        private GraphicsState? _state;
        private GraphicsState? _template;
        private ContentTransform _ctm;

        public StreamEntry(GraphicsState state, TextStateSnapshot text)
        {
            _state = state;
            Text = text;
        }

        /// <summary>
        /// An entry state that is <paramref name="template"/> under <paramref name="ctm"/>,
        /// copied on first read. The template must not change afterwards.
        /// </summary>
        public StreamEntry(GraphicsState template, ContentTransform ctm, TextStateSnapshot text) =>
            Rearm(template, ctm, text);

        /// <summary>
        /// Become the entry of another stream, as the lazy constructor makes one; for an entry
        /// reused by every cell at one nesting depth, once the previous cell has exited.
        /// </summary>
        public void Rearm(GraphicsState template, ContentTransform ctm, TextStateSnapshot text)
        {
            _state = null;
            _template = template;
            _ctm = ctm;
            Text = text;
        }

        public GraphicsState State => _state ??= Freeze();

        public TextStateSnapshot Text { get; private set; } = null!;

        private GraphicsState Freeze()
        {
            var frozen = _template!.Clone();
            frozen.SetCtm(_ctm);
            frozen.Entry = this;
            return frozen;
        }
    }
}
