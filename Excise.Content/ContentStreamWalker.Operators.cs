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
    #region Operator execution

    /// <summary>
    /// A window onto the tail of the accumulated operand list — the operands an
    /// operator actually takes.
    ///
    /// <para>§7.8.2: an operator's operands are the objects that IMMEDIATELY
    /// precede it. When a stream leaves extra objects on the list (malformed,
    /// but it happens), the operator's own operands are the LAST n, not the
    /// first n. Reading from the front instead silently mis-executes:
    /// <c>&lt;&lt;/K /V&gt;&gt; (Text) Tj</c> showed the DICTIONARY and dropped
    /// the string. That was a real divergence — ContentStreamParser lost the
    /// text and TextExtractor did not, because the extractor's tokenizer
    /// discarded dictionaries outright — and #980's gate documented it as
    /// untested rather than pinning it. Consolidating the walk forced the
    /// question; this answers it in the direction that keeps the text.</para>
    ///
    /// <para>The view is EXECUTION-only. The sink still receives the complete
    /// operand list, so <see cref="ContentStreamWriter"/> round-trips every
    /// token that was there — trimming what gets recorded would turn a
    /// mis-execution into data loss on rewrite, which for redaction output is
    /// the worse failure.</para>
    /// </summary>
    private readonly struct OperandView(List<PdfObject> items, int offset, int count)
    {
        public int Count => count;
        public PdfObject this[int index] => items[offset + index];
    }

    /// <summary>
    /// Operand counts for the operators whose arity ISO 32000-2 fixes. Absent =
    /// variable (<c>SC</c>/<c>SCN</c>/<c>sc</c>/<c>scn</c> take as many colour
    /// components as the space has) and left untrimmed.
    /// </summary>
    private static readonly Dictionary<string, int> OperatorArity = new()
    {
        ["q"] = 0,
        ["Q"] = 0,
        ["BT"] = 0,
        ["ET"] = 0,
        ["T*"] = 0,
        ["n"] = 0,
        ["h"] = 0,
        ["W"] = 0,
        ["W*"] = 0,
        ["S"] = 0,
        ["s"] = 0,
        ["f"] = 0,
        ["F"] = 0,
        ["f*"] = 0,
        ["B"] = 0,
        ["B*"] = 0,
        ["b"] = 0,
        ["b*"] = 0,
        ["EMC"] = 0,
        ["BX"] = 0,
        ["EX"] = 0,

        ["Tj"] = 1,
        ["TJ"] = 1,
        ["'"] = 1,
        ["Tc"] = 1,
        ["Tw"] = 1,
        ["Tz"] = 1,
        ["TL"] = 1,
        ["Ts"] = 1,
        ["Tr"] = 1,
        ["w"] = 1,
        ["J"] = 1,
        ["j"] = 1,
        ["M"] = 1,
        ["i"] = 1,
        ["ri"] = 1,
        ["gs"] = 1,
        ["Do"] = 1,
        ["sh"] = 1,
        ["CS"] = 1,
        ["cs"] = 1,
        ["G"] = 1,
        ["g"] = 1,
        ["BMC"] = 1,
        ["MP"] = 1,

        ["Td"] = 2,
        ["TD"] = 2,
        ["m"] = 2,
        ["l"] = 2,
        ["Tf"] = 2,
        ["d"] = 2,
        ["d0"] = 2,
        ["BDC"] = 2,
        ["DP"] = 2,

        ["\""] = 3,
        ["rg"] = 3,
        ["RG"] = 3,

        ["re"] = 4,
        ["v"] = 4,
        ["y"] = 4,
        ["k"] = 4,
        ["K"] = 4,

        ["c"] = 6,
        ["cm"] = 6,
        ["Tm"] = 6,
        ["d1"] = 6,
    };

    /// <summary>
    /// The operands <paramref name="name"/> executes with, as a window onto
    /// <paramref name="operands"/>: the last n, where n is the arity ISO 32000-2
    /// fixes, or every operand when the arity is variable. The one rule both
    /// this walk and <see cref="ContentOperator.ExecutedOperands"/> use, so what
    /// redaction rewrites is what was drawn and located (#2252).
    ///
    /// <para>A text show's window ends at its LAST operand of the type it draws:
    /// a string for <c>Tj</c>, <c>'</c> and <c>"</c>, an array for <c>TJ</c>.
    /// Objects of another type after it are skipped (#2254). MuPDF keeps the
    /// last string and the last array in slots of their own and draws
    /// <c>(Hello) 5 Tj</c>, <c>(Hello) /N Tj</c> and <c>[(Hello)] (x) TJ</c>.
    /// Poppler and Ghostscript reject the operand type and draw nothing.
    /// Redaction must see what any major reader draws, so the walk takes
    /// MuPDF's reading. With nothing of that type, the plain trailing
    /// window stands (and draws nothing). A <c>"</c> with fewer than three
    /// operands in its window gets 0 for the missing <c>aw</c>/<c>ac</c>,
    /// as MuPDF does.</para>
    /// </summary>
    internal static (int Start, int Count) ExecutedWindow(string name, IReadOnlyList<PdfObject> operands)
    {
        if (!OperatorArity.TryGetValue(name, out var arity)) return (0, operands.Count);
        var end = operands.Count;   // exclusive
        if (name is "Tj" or "'" or "\"" or "TJ")
        {
            for (var i = operands.Count - 1; i >= 0; i--)
            {
                if (name == "TJ" ? operands[i] is PdfArray : operands[i] is PdfString)
                {
                    end = i + 1;
                    break;
                }
            }
        }
        var start = Math.Max(0, end - arity);
        return (start, end - start);
    }

    private static OperandView Arguments(string name, List<PdfObject> operands)
    {
        var (start, count) = ExecutedWindow(name, operands);
        return new OperandView(operands, start, count);
    }

    private void ExecuteOperator<TSink>(string name, OperandView operands, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        if (ExecuteGraphicsStateOperator(name, operands)) return;
        if (ExecuteTextObjectOperator(name)) return;
        if (!TSink.ObservesText && IsTextOperator(name)) return;
        if (ExecuteTextStateOperator(name, operands)) return;
        if (ExecuteTextPositioningOperator(name, operands)) return;
        if (ExecuteTextShowingOperator(name, operands, ref sink)) return;
        if (ExecuteClippingOperator(name)) return;
        if (IsPathConstruction(name))
        {
            RecordPathOperator(name, operands);
            return;
        }
        ExecuteColorOperator(name, operands);
    }

    /// <summary>Text state, positioning and showing (§9.3.1, §9.4.2, §9.4.3): all start with T, but for two.</summary>
    private static bool IsTextOperator(string name) => name[0] is 'T' or '\'' or '"';

    private bool ExecuteGraphicsStateOperator(string name, OperandView operands)
    {
        switch (name)
        {
            case "q":
                {
                    // §8.4.1 Table 52 puts the TEXT state parameters (font +
                    // size, Tc, Tw, Tz, TL, Ts, Tr) in the GRAPHICS state, so
                    // `q` saves them and `Q` restores them. Neither content
                    // parser did until #983: a producer that brackets a
                    // differently-styled run in q/Q left the font size, spacing
                    // and leading of that run applied to everything after the
                    // `Q`. mutool corroborates the spec reading (its stext
                    // reports the pre-`q` size after `Q`).
                    ThrowIfTooManySavedStates(_stateStack.Count);
                    var saved = _state.Clone();
                    saved.SavedTextState = CaptureTextState();
                    _stateStack.Push(saved);
                }
                return true;

            case "Q":
                // #1901: never below the current stream's floor — popping the
                // invoker's entry put the rest of the form under the page's
                // outer state and left the page's own `Q` nothing to pop.
                if (_stateStack.Count > _stateStackFloor)
                {
                    _state = _stateStack.Pop();
                    if (_state.SavedTextState is { } restored)
                        RestoreTextState(restored);
                }
                return true;

            case "cm":
                if (operands.Count >= 6)
                {
                    var a = GetNumber(operands[0]);
                    var b = GetNumber(operands[1]);
                    var c = GetNumber(operands[2]);
                    var d = GetNumber(operands[3]);
                    var e = GetNumber(operands[4]);
                    var f = GetNumber(operands[5]);
                    _state.MultiplyCtm(a, b, c, d, e, f);
                }
                return true;

            case "w":
                if (operands.Count >= 1)
                    _state.LineWidth = GetNumber(operands[0]);
                return true;

            case "J":
                if (operands.Count >= 1)
                    _state.LineCap = (int)GetNumber(operands[0]);
                return true;

            case "j":
                if (operands.Count >= 1)
                    _state.LineJoin = (int)GetNumber(operands[0]);
                return true;

            case "M":
                if (operands.Count >= 1)
                    _state.MiterLimit = GetNumber(operands[0]);
                return true;

            case "d":
                if (operands.Count >= 1)
                    SetDash(operands[0] as PdfArray, operands.Count >= 2 ? GetNumber(operands[1]) : 0);
                return true;

            case "gs":
                if (operands.Count >= 1 && operands[0] is PdfName gsName && _page != null)
                    ApplyExtGState(gsName.Value);
                return true;

            case "ri":
                if (operands.Count >= 1 && operands[0] is PdfName intentName)
                    _state.RenderingIntent = ColorSpaces.PdfRenderingIntents.FromName(intentName.Value);
                return true;

            // Path PAINTING consumes the pending clip (§8.5.4). The path's own
            // bounds are a sink concern — the walker owns only what survives
            // q/Q.
            case "S":
            case "s":
            case "f":
            case "F":
            case "f*":
            case "B":
            case "B*":
            case "b":
            case "b*":
            case "n":
                // §8.5.4: W/W* intersect the clipping path with the current path after the
                // painting operator has painted it.
                if (_state.PendingClip != null && !_path.IsEmpty)
                    _state.Clip = _path.ToClip(_state.PendingClip == "W*", _state.CtmTransform, _state.Clip);
                _state.PendingClip = null;
                _path.Clear();
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// The §8.4.1 Table 52 text-state parameters, plus the per-font state
    /// <c>Tf</c> derives from the font dictionary. Restoring the NAME and SIZE
    /// alone would leave a walker that reports "F1 @ 12" while decoding through
    /// the bracketed font's ToUnicode/CID maps, which is a worse failure than
    /// not restoring at all. The derived members are all
    /// immutable-per-font references, so this is a handful of pointer copies —
    /// no <see cref="LoadFont"/> re-parse on restore.
    ///
    /// The text matrix is deliberately ABSENT: Table 52 does not list it, it is
    /// reset by <c>BT</c>, and q/Q may not appear inside a text object (§8.2).
    /// #983.
    ///
    /// <para>A class, not a struct: <see cref="ContentStreamParser"/> stamps one
    /// on every text-showing operator it emits (<see cref="ContentOperator.TextState"/>),
    /// and a struct would widen every operator, not only those.</para>
    /// </summary>
    /// <param name="SelectedFontName">The name the last <c>Tf</c> gave; null before the first.</param>
    /// <param name="FontExtGState">The ExtGState whose <c>/Font</c> entry
    /// (§8.4.5 Table 58) selected the current font, or null when <c>Tf</c> did.
    /// Such a font has no resource name for <see cref="FontName"/> to hold,
    /// so a consumer that re-emits text under this state re-applies the
    /// ExtGState instead (#1830).</param>
    internal sealed record TextStateSnapshot(
        double FontSize,
        string? SelectedFontName,
        string? FontExtGState,
        PdfDictionary? CurrentFont,
        Fonts.GlyphUnicodeDecoder Decoder,
        bool Is2ByteFont,
        PdfDictionary? CidFontDict,
        Fonts.CidFontWidths? CidMetrics,
        bool IsVerticalWriting,
        Fonts.CidCMap? RegisteredEncodingCMap,
        IReadOnlyDictionary<int, string>? RegisteredCidToUnicode,
        double TextLeading,
        double CharSpacing,
        double WordSpacing,
        double HorizontalScaling,
        double TextRise,
        int TextRenderMode)
    {
        /// <summary>The font's resource name, empty when there is none.</summary>
        public string FontName => SelectedFontName ?? "";
    }

    internal TextStateSnapshot CaptureTextState() => new(
        _fontSize, _fontName, _fontExtGState, _currentFont, _decoder, _is2ByteFont,
        _cidFontDict, _cidMetrics, _isVerticalWriting, _registeredEncodingCMap,
        _registeredCidToUnicode, _textLeading, _charSpacing, _wordSpacing,
        _horizontalScaling, _textRise, _textRenderMode);

    private void RestoreTextState(TextStateSnapshot s)
    {
        _fontSize = s.FontSize;
        _fontName = s.SelectedFontName;
        _fontExtGState = s.FontExtGState;
        _currentFont = s.CurrentFont;
        _decoder = s.Decoder;
        _is2ByteFont = s.Is2ByteFont;
        _cidFontDict = s.CidFontDict;
        _cidMetrics = s.CidMetrics;
        _isVerticalWriting = s.IsVerticalWriting;
        _registeredEncodingCMap = s.RegisteredEncodingCMap;
        _registeredCidToUnicode = s.RegisteredCidToUnicode;
        _textLeading = s.TextLeading;
        _charSpacing = s.CharSpacing;
        _wordSpacing = s.WordSpacing;
        _horizontalScaling = s.HorizontalScaling;
        _textRise = s.TextRise;
        _textRenderMode = s.TextRenderMode;
    }

    private bool ExecuteTextObjectOperator(string name)
    {
        switch (name)
        {
            case "BT":
                _tm_a = 1; _tm_b = 0; _tm_c = 0; _tm_d = 1; _tm_e = 0; _tm_f = 0;
                _tlm_e = 0; _tlm_f = 0;
                return true;

            case "ET":
                return true;

            default:
                return false;
        }
    }

    private string ShareFontName(string fontName)
    {
        _fontNames ??= new Dictionary<string, string>(StringComparer.Ordinal);
        if (_fontNames.TryGetValue(fontName, out var shared))
            return shared;
        _fontNames[fontName] = fontName;
        return fontName;
    }

    private bool ExecuteTextStateOperator(string name, OperandView operands)
    {
        switch (name)
        {
            case "Tf":
                if (operands.Count >= 2)
                {
                    _fontName = operands[0] is PdfName n ? ShareFontName(n.Value) : "";
                    _fontExtGState = null;
                    _fontSize = GetNumber(operands[1]);
                    LoadFont();
                }
                return true;

            case "TL":
                if (operands.Count >= 1)
                    _textLeading = GetNumber(operands[0]);
                return true;

            case "Tc":
                if (operands.Count >= 1)
                    _charSpacing = GetNumber(operands[0]);
                return true;

            case "Tw":
                if (operands.Count >= 1)
                    _wordSpacing = GetNumber(operands[0]);
                return true;

            case "Tz":
                if (operands.Count >= 1)
                    _horizontalScaling = GetNumber(operands[0]);
                return true;

            case "Tr":
                // §9.3.6. Carried to the sinks since #1607 -- an invisible
                // glyph is extractable text that never appears on the page.
                if (operands.Count >= 1)
                    _textRenderMode = (int)GetNumber(operands[0]);
                return true;

            case "Ts":
                if (operands.Count >= 1)
                    _textRise = GetNumber(operands[0]);
                return true;

            default:
                return false;
        }
    }

    private bool ExecuteTextPositioningOperator(string name, OperandView operands)
    {
        switch (name)
        {
            case "Td":
                MoveTextPosition(operands, setLeading: false);
                return true;

            case "TD":
                MoveTextPosition(operands, setLeading: true);
                return true;

            case "Tm":
                if (operands.Count >= 6)
                {
                    _tm_a = GetNumber(operands[0]);
                    _tm_b = GetNumber(operands[1]);
                    _tm_c = GetNumber(operands[2]);
                    _tm_d = GetNumber(operands[3]);
                    _tm_e = GetNumber(operands[4]);
                    _tm_f = GetNumber(operands[5]);
                    _tlm_e = _tm_e;
                    _tlm_f = _tm_f;
                }
                return true;

            case "T*":
                MoveToNextTextLine();
                return true;

            default:
                return false;
        }
    }

    private bool ExecuteTextShowingOperator<TSink>(string name, OperandView operands, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        switch (name)
        {
            case "Tj":
                if (operands.Count >= 1)
                {
                    sink.OnTextShowBegin();
                    ShowTextObject(operands[0], ref sink);
                    sink.OnTextShowEnd();
                }
                return true;

            case "TJ":
                if (operands.Count >= 1 && operands[0] is PdfArray arr)
                {
                    sink.OnTextShowBegin();
                    ShowTextArray(arr, ref sink);
                    sink.OnTextShowEnd();
                }
                return true;

            case "'":
                MoveToNextTextLine();
                if (operands.Count >= 1)
                {
                    sink.OnTextShowBegin();
                    ShowTextObject(operands[0], ref sink);
                    sink.OnTextShowEnd();
                }
                return true;

            case "\"":
                if (operands.Count >= 1)
                {
                    // aw ac string; a short window (#2254) reads 0 for what is
                    // missing, from the end: (s) is aw 0 ac 0, 5 (s) is aw 5 ac 0.
                    _wordSpacing = operands.Count >= 2 ? GetNumber(operands[0]) : 0;
                    _charSpacing = operands.Count >= 3 ? GetNumber(operands[1]) : 0;
                    MoveToNextTextLine();
                    sink.OnTextShowBegin();
                    ShowTextObject(operands[operands.Count - 1], ref sink);
                    sink.OnTextShowEnd();
                }
                return true;

            default:
                return false;
        }
    }

    private PathRecorder _path = new();

    /// <summary>The path under construction. In <see cref="IContentStreamSink.OnOperator"/> of a painting operator, the path it paints.</summary>
    internal PathRecorder CurrentPath => _path;

    private void RecordPathOperator(string name, OperandView operands)
    {
        double N(int i) => i < operands.Count ? GetNumber(operands[i]) : 0;
        switch (name)
        {
            case "m" when operands.Count >= 2: _path.MoveTo(N(0), N(1)); break;
            case "l" when operands.Count >= 2: _path.LineTo(N(0), N(1)); break;
            case "c" when operands.Count >= 6: _path.CurveTo(N(0), N(1), N(2), N(3), N(4), N(5)); break;
            case "v" when operands.Count >= 4: _path.CurveFromCurrent(N(0), N(1), N(2), N(3)); break;
            case "y" when operands.Count >= 4: _path.CurveToEnd(N(0), N(1), N(2), N(3)); break;
            case "h": _path.Close(); break;
            case "re" when operands.Count >= 4: _path.Rectangle(N(0), N(1), N(2), N(3)); break;
        }
    }

    private bool ExecuteClippingOperator(string name)
    {
        switch (name)
        {
            case "W":
                _state.PendingClip = "W";
                return true;

            case "W*":
                _state.PendingClip = "W*";
                return true;

            default:
                return false;
        }
    }

    private void ExecuteColorOperator(string name, OperandView operands)
    {
        if (name is "d1")
        {
            // §9.6.5: d1 declares an uncoloured glyph; its colour comes from
            // the show, and colour operators in the procedure are ignored.
            if (_state.InType3Glyph) _state.ColorLocked = true;
            return;
        }

        if (!IsColorOperator(name) || _state.ColorLocked)
            return;

        // Any colour operator replaces a pattern selection; scn/SCN with a
        // name operand makes one (§8.7.3.1), remembering the stream it was
        // selected in (§8.7.2).
        switch (name)
        {
            case "scn":
                if (operands.Count >= 1 && operands[operands.Count - 1] is PdfName fillPattern)
                {
                    _state.FillPatternName = fillPattern.Value;
                    _state.FillPatternEntry = _state.Entry;
                }
                else
                {
                    ClearFillPattern();
                }
                break;
            case "SCN":
                if (operands.Count >= 1 && operands[operands.Count - 1] is PdfName strokePattern)
                {
                    _state.StrokePatternName = strokePattern.Value;
                    _state.StrokePatternEntry = _state.Entry;
                }
                else
                {
                    ClearStrokePattern();
                }
                break;
            case "cs" or "sc" or "g" or "rg" or "k":
                ClearFillPattern();
                break;
            case "CS" or "SC" or "G" or "RG" or "K":
                ClearStrokePattern();
                break;
        }

        var stroking = name is "CS" or "SC" or "SCN" or "G" or "RG" or "K";
        var current = stroking ? _state.StrokeColor : _state.FillColor;
        var resources = CurrentResources;
        if (_executingOp is { } op && _colorSettings.TryGetValue(op, out var kept)
            && (kept.Setting.Kind == ColorSettingKind.Device
                || (ReferenceEquals(kept.Current, current) && ReferenceEquals(kept.Resources, resources))))
        {
            if (stroking) _state.StrokeColor = kept.Setting;
            else _state.FillColor = kept.Setting;
            return;
        }

        var next = name switch
        {
            "CS" or "cs" => operands.Count >= 1 && operands[0] is PdfName space
                ? new ColorSetting(ColorSettingKind.Space, space.Value, null, current, resources)
                : null,
            "G" or "g" => DeviceColor("DeviceGray", 1),
            "RG" or "rg" => DeviceColor("DeviceRGB", 3),
            "K" or "k" => DeviceColor("DeviceCMYK", 4),
            _ => new ColorSetting(ColorSettingKind.Components, current.Space, CopyOperands(operands), current, resources),
        };
        if (next == null)
            return;
        if (stroking) _state.StrokeColor = next;
        else _state.FillColor = next;
        // The same setting for the same operator under the same colour and resources, so
        // what the renderer derives from it is derived once (#2386 step 6h).
        if (_executingOp != null)
            _colorSettings[_executingOp] = (current, resources, next);

        // §8.6.8: too few operands leave the colour as it was.
        ColorSetting? DeviceColor(string space, int components) => operands.Count >= components
            ? new ColorSetting(ColorSettingKind.Device, space, CopyOperands(operands), null, null)
            : null;
    }

    private static PdfObject[] CopyOperands(OperandView operands)
    {
        var copy = new PdfObject[operands.Count];
        for (var i = 0; i < copy.Length; i++)
            copy[i] = operands[i];
        return copy;
    }

    private PdfDictionary? CurrentResources => _resourcesStack.Count > 0 ? _resourcesStack.Peek() : null;

    private readonly Dictionary<ContentOperator, (ColorSetting Current, PdfDictionary? Resources, ColorSetting Setting)> _colorSettings =
        new(ReferenceEqualityComparer.Instance);

    private void ClearFillPattern()
    {
        _state.FillPatternName = null;
        _state.FillPatternEntry = null;
    }

    private void ClearStrokePattern()
    {
        _state.StrokePatternName = null;
        _state.StrokePatternEntry = null;
    }

    private static bool IsColorOperator(string name) => name is
        "CS" or "cs" or "SC" or "SCN" or "sc" or "scn" or "G" or "g" or "RG" or "rg" or "K" or "k";

    private void MoveTextPosition(OperandView operands, bool setLeading)
    {
        if (operands.Count < 2)
            return;

        var tx = GetNumber(operands[0]);
        var ty = GetNumber(operands[1]);
        if (setLeading)
            _textLeading = -ty;

        // §9.4.2: Tlm' = [1 0 0 1 tx ty] × Tlm — text-space offset composed
        // through the matrix's linear part. The raw add stacked every line of
        // a `1 Tf` + scaled-`Tm` document onto the first, which both made
        // operator bboxes overlap lines they weren't on and marched extracted
        // letters off-page under flipped matrices (#942/#899).
        _tlm_e += tx * _tm_a + ty * _tm_c;
        _tlm_f += tx * _tm_b + ty * _tm_d;
        _tm_e = _tlm_e;
        _tm_f = _tlm_f;
    }

    private void MoveToNextTextLine()
    {
        // §9.4.2: T* ≡ `0 -TL Td` — composed like MoveTextPosition above.
        _tlm_e += -_textLeading * _tm_c;
        _tlm_f += -_textLeading * _tm_d;
        _tm_e = _tlm_e;
        _tm_f = _tlm_f;
    }

    #endregion
}
