using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Threading;
using Excise.Fonts;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Content;

partial class ContentStreamWalker
{

    #region Glyph walk

    private void ShowTextObject<TSink>(PdfObject obj, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        // Use the RAW string bytes. Text-showing operands are font-encoded
        // byte codes, not PDFDoc/UTF-16 text — round-tripping through
        // PdfString.Value's document-string decode heuristics and Latin-1
        // mangles any byte the heuristic maps above U+00FF (Latin-1 clamps it
        // to '?'), which garbled every multi-byte CJK code (#515).
        if (obj is PdfString ps)
            ShowTextBytes(ps.Bytes, -1, ref sink);   // -1: a plain Tj, not a TJ array element
    }

    private void ShowTextArray<TSink>(PdfArray arr, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        int elementIndex = 0;
        foreach (var item in arr)
        {
            if (item is PdfString ps)
            {
                // Raw font-encoded bytes — see ShowTextObject (#515).
                ShowTextBytes(ps.Bytes, elementIndex, ref sink);
            }
            else if (item is PdfInteger pi)
            {
                ApplyTjAdjustment(pi.Value, ref sink);
            }
            else if (item is PdfReal pr)
            {
                ApplyTjAdjustment(pr.Value, ref sink);
            }
            elementIndex++;   // #1092: every array item is an element, adjustments included
        }
    }

    private void ShowTextBytes<TSink>(byte[] bytes, int tjElementIndex, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        sink.OnStringBegin();

        if (_registeredEncodingCMap != null)
        {
            // Registered CMap codespaces drive segmentation — mixed 1/2-byte
            // codes (90ms-RKSJ-H) would be garbled by a fixed stride (#515).
            int offset = 0;   // #1092: byte offset of this code within the operand
            foreach (var (code, cid, byteLength) in _registeredEncodingCMap.DecodeDetailed(bytes))
            {
                EmitGlyph(code, cid, byteLength, offset, tjElementIndex, ref sink);
                offset += byteLength;
            }
        }
        else
        {
            int stride = _is2ByteFont ? 2 : 1;
            for (int i = 0; i + stride <= bytes.Length; i += stride)
            {
                int charCode = _is2ByteFont
                    ? (bytes[i] << 8) | bytes[i + 1]
                    : bytes[i];
                EmitGlyph(charCode, charCode, stride, i, tjElementIndex, ref sink);  // #1092: i is the byte offset
            }
        }

        sink.OnStringEnd(bytes.Length);
    }

    /// <summary>
    /// Resolve one glyph for a decoded source code and advance the pen.
    /// <paramref name="cid"/> equals <paramref name="charCode"/> except under a
    /// registered encoding CMap (#515); widths are CID-keyed (§9.7.4.3).
    /// </summary>
    private void EmitGlyph<TSink>(
        int charCode, int cid, int byteLength, int operandByteOffset, int tjElementIndex, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        var unicode = _decoder.Decode(charCode, cid, _registeredCidToUnicode);
        var charWidth = GetCharWidth(cid);

        // Transform position. §9.4.4 puts the rise in the text rendering
        // matrix as the translation (0, Ts) INSIDE Tm, so it is a text-space
        // offset and must be composed through the matrix's linear part —
        // the same §9.4.2 arithmetic MoveTextPosition does. Adding it raw to
        // _tm_f put a `6 Ts` under a `12 0 0 12 Tm` matrix 6 units up
        // instead of 72 (#980).
        var (x, y) = TransformTextPoint(
            _tm_e + _textRise * _tm_c,
            _tm_f + _textRise * _tm_d);

        // Glyph advance and ascent are TEXT-space DISPLACEMENTS. Th
        // (horizontal scaling) applies only in horizontal writing
        // (§9.2.4/§9.4.4).
        var advanceTextSpace = _isVerticalWriting
            ? charWidth * _fontSize / 1000.0
            : charWidth * _fontSize * (_horizontalScaling / 100.0) / 1000.0;
        // #1190: for a Type3 font the ascent, like the advance width (#1103),
        // must be scaled by the /FontMatrix — the vertical factor FontMatrix[3].
        // Without it a 299 Tf Type3 glyph (glyph-space units) built a 299-unit-tall
        // cell that pushed the centre off the page, so the #1101 visible-window
        // match tally rejected it and RedactText reported 0 while still removing it.
        // No-op (1.0) for non-Type3 and the ubiquitous [0.001 0 0 0.001] matrix.
        var ascentTextSpace = _fontSize * Type3HeightScale(_currentFont);

        // Map both displacements through the text-matrix × CTM linear parts
        // before they touch the user-space pen position — adding the raw
        // text-space scalars onto (x, y) drops the matrix scale, which under
        // the ubiquitous `1 Tf` + `s 0 0 s Tm` producer idiom yielded a box
        // s times too small in BOTH axes while the pen advance (which DOES
        // apply the matrix) kept positions correct (#833/#980).
        var (wx, wy) = TransformTextVector(advanceTextSpace, 0);
        var (hx, hy) = TransformTextVector(0, ascentTextSpace);
        var glyphWidth = Math.Sqrt(wx * wx + wy * wy);

        // Word spacing fires only on the SINGLE-BYTE code 32 (§9.3.3).
        var spacing = _charSpacing;
        if (byteLength == 1 && charCode == 32) spacing += _wordSpacing;

        PdfRectangle cell;
        double displacementThousandths;
        double ty = 0;

        if (_isVerticalWriting)
        {
            // Vertical writing (§9.7.4.3): the pen is the VERTICAL origin —
            // the cell is centered on it via the /W2 position vector (default
            // vx = w0/2) and spans DOWN by the vertical displacement w1y.
            var vm = GetVerticalMetrics(cid);
            var (vxx, _) = TransformTextVector(vm.Vx * _fontSize / 1000.0, 0);
            var (chx, chy) = TransformTextVector(0, Math.Abs(vm.W1Y) * _fontSize / 1000.0);
            var cellHeight = Math.Sqrt(chx * chx + chy * chy);
            if (cellHeight <= 0) cellHeight = Math.Abs(hy) > 0 ? Math.Abs(hy) : glyphWidth;
            cell = new PdfRectangle(x - vxx, y - cellHeight, x - vxx + glyphWidth, y);

            // ty = w1y·Tfs + Tc + Tw from /W2 (else /DW2, default −1000 → down
            // the page), no Th (§9.4.4).
            displacementThousandths = vm.W1Y;
            ty = (vm.W1Y / 1000.0) * _fontSize + spacing;
        }
        else
        {
            cell = AxisAlignedBox(x, y, wx, wy, hx, hy);
            displacementThousandths = charWidth;
        }

        // #2008: the advance direction, from the matrices alone so a zero-width
        // glyph has one too. A degenerate matrix has none; it reads as upright.
        // tx = (w0·Tfs + Tc + Tw)·Th (§9.4.4): a negative Tfs reverses the advance
        // like a negative Th does. A `-140 Tf` under a negative-scale Tm writes
        // upright text left to right; without the Tfs sign it read as turned by π,
        // and the join measured every gap from the wrong edge ("S im u ltaneously",
        // 0086649, #2242).
        var advanceSign = (_horizontalScaling < 0) != (_fontSize < 0) ? -1 : 1;
        var (bx, by) = TransformTextVector(advanceSign, 0);
        var baselineAngle = bx == 0 && by == 0 ? 0 : Math.Atan2(by, bx);

        // tx = (w0·Tfs + Tc + Tw)·Th: Tc runs with the glyph advance unless Tfs
        // reverses it. |(bx, by)| is the matrices' scale along the advance.
        var charSpacingAlongAdvance = _isVerticalWriting
            ? 0
            : _charSpacing * Math.Abs(_horizontalScaling) / 100.0 * Math.Sqrt(bx * bx + by * by)
              * (_fontSize < 0 ? -1 : 1);

        var glyph = new WalkedGlyph(
            charCode, cid, byteLength, unicode,
            x, y, cell, glyphWidth,
            _fontSize, _fontName ?? "",
            displacementThousandths, spacing, _isVerticalWriting, _isCidFont,
            operandByteOffset, tjElementIndex, _textRenderMode, baselineAngle,
            charSpacingAlongAdvance);
        sink.OnGlyph(in glyph);

        // Advance the text position (§9.4.4).
        if (_isVerticalWriting)
        {
            _tm_e += ty * _tm_c;
            _tm_f += ty * _tm_d;
        }
        else
        {
            // tx = (w0·Tfs + Tc + Tw)·Th — the spacing terms sit INSIDE
            // the horizontal-scaling factor (§9.4.4). #734
            var tx = ((charWidth / 1000.0) * _fontSize + spacing) * (_horizontalScaling / 100.0);
            _tm_e += tx * _tm_a;
            _tm_f += tx * _tm_b;
        }
    }

    /// <summary>
    /// TJ position adjustment, subtracted from the coordinate of the WRITING
    /// direction (§9.4.3): horizontal → tx (scaled by Th), vertical → ty
    /// (no Th). #515
    /// </summary>
    private void ApplyTjAdjustment<TSink>(double adj, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        if (_isVerticalWriting)
        {
            var ty = -(adj / 1000.0) * _fontSize;
            _tm_e += ty * _tm_c;
            _tm_f += ty * _tm_d;
        }
        else
        {
            // tx is a TEXT-SPACE distance and must be composed through the
            // matrix's linear part exactly like the §9.4.4 glyph advance above
            // — `e -= tx` is correct only for an unscaled, unrotated Tm. #1391
            // is the §9.4.3 survivor of the same defect #942 fixed for §9.4.2:
            // under the ubiquitous `/F1 1 Tf` + scaled-`Tm` idiom every TJ
            // kern was applied at 1/scale of its true size, and under a
            // rotated matrix it moved the wrong AXIS entirely.
            var tx = -(adj / 1000.0) * _fontSize * (_horizontalScaling / 100.0);
            _tm_e += tx * _tm_a;
            _tm_f += tx * _tm_b;
        }

        sink.OnTjAdjustment(adj);
    }

    /// <summary>
    /// Vertical metrics for <paramref name="cid"/> — /W2, else the §9.7.4.3
    /// defaults (w1y from /DW2, v = (w0∕2, DW2[0])).
    /// </summary>
    private Excise.Fonts.CidVerticalMetrics GetVerticalMetrics(int cid)
        => _cidMetrics?.GetVerticalMetrics(cid)
            ?? new Excise.Fonts.CidVerticalMetrics(
                Excise.Fonts.CidFontWidths.SpecDefaultVerticalDisplacement,
                GetCharWidth(cid) / 2,
                Excise.Fonts.CidFontWidths.SpecDefaultVerticalOriginY);

    private (double x, double y) TransformTextPoint(double tx, double ty)
    {
        // Apply CTM to text position
        var x = tx * _state.Ctm_a + ty * _state.Ctm_c + _state.Ctm_e;
        var y = tx * _state.Ctm_b + ty * _state.Ctm_d + _state.Ctm_f;
        return (x, y);
    }

    /// <summary>
    /// Map a text-space DISPLACEMENT vector through the LINEAR parts of the
    /// text matrix and then the CTM (no translation). Glyph width/height are
    /// displacements, not points (#833, #980).
    /// </summary>
    private (double dx, double dy) TransformTextVector(double vx, double vy)
    {
        var tx = vx * _tm_a + vy * _tm_c;
        var ty = vx * _tm_b + vy * _tm_d;
        return (tx * _state.Ctm_a + ty * _state.Ctm_c,
                tx * _state.Ctm_b + ty * _state.Ctm_d);
    }

    /// <summary>
    /// Axis-aligned bounding box of the parallelogram spanned from origin
    /// (<paramref name="ox"/>, <paramref name="oy"/>) by the width vector
    /// (wx, wy) and height vector (hx, hy) (#833, #980).
    /// </summary>
    private static PdfRectangle AxisAlignedBox(
        double ox, double oy, double wx, double wy, double hx, double hy)
    {
        double x2 = ox + wx, x3 = ox + hx, x4 = ox + wx + hx;
        double y2 = oy + wy, y3 = oy + hy, y4 = oy + wy + hy;
        double left = Math.Min(Math.Min(ox, x2), Math.Min(x3, x4));
        double right = Math.Max(Math.Max(ox, x2), Math.Max(x3, x4));
        double bottom = Math.Min(Math.Min(oy, y2), Math.Min(y3, y4));
        double top = Math.Max(Math.Max(oy, y2), Math.Max(y3, y4));
        return new PdfRectangle(left, bottom, right, top);
    }

    #endregion


    #region Font resolution

    private void ApplyExtGState(string gsName)
    {
        // Through the resources in scope (§8.10.1), as Tf's font and Do's
        // XObject are: a form's own /ExtGState shadows the page's. Reading the
        // page's alone gave a form's `/GS1 gs` the page's /GS1, so its /Font
        // set the wrong font and glyph cells (#2292).
        if (ResolveResource("ExtGState", gsName) is not PdfDictionary gsDict) return;

        if (gsDict.ContainsKey("LW")) _state.LineWidth = gsDict.ResolveNumber(_page?.Document, "LW", _state.LineWidth);
        if (gsDict.ContainsKey("LC")) _state.LineCap = gsDict.ResolveInt(_page?.Document, "LC", _state.LineCap);
        if (gsDict.ContainsKey("LJ")) _state.LineJoin = gsDict.ResolveInt(_page?.Document, "LJ", _state.LineJoin);
        if (gsDict.ContainsKey("ML")) _state.MiterLimit = gsDict.ResolveNumber(_page?.Document, "ML", _state.MiterLimit);
        // §8.4.5 Table 58 /D: [dashArray dashPhase], as the d operator's operands.
        if (Resolve(gsDict.GetOptional("D")) is PdfArray { Count: >= 1 } dash)
            SetDash(Resolve(dash[0]) as PdfArray, dash.Count >= 2 && Resolve(dash[1]) is { } phase ? GetNumber(phase) : 0);
        // Transparency parameters (§11.6.4)
        if (gsDict.ContainsKey("ca")) _state.FillAlpha = gsDict.ResolveNumber(_page?.Document, "ca", _state.FillAlpha);
        if (gsDict.ContainsKey("CA")) _state.StrokeAlpha = gsDict.ResolveNumber(_page?.Document, "CA", _state.StrokeAlpha);
        // §11.3.5: a name or an array of names, first recognised one wins (#2230).
        if (gsDict.ContainsKey("BM"))
            _state.BlendMode = Excise.Objects.ColorSpaces.PdfBlendModes.FromObject(gsDict.GetOptional("BM"), _page?.Document);
        if (gsDict.ContainsKey("AIS")) _state.AlphaIsShape = gsDict.ResolveBool(_page?.Document, "AIS", _state.AlphaIsShape);
        // Table 58: /OP sets both flags when the same dictionary has no /op; /OPM persists.
        if (gsDict.ContainsKey("OP"))
        {
            _state.StrokeOverprint = gsDict.ResolveBool(_page?.Document, "OP");
            if (!gsDict.ContainsKey("op"))
                _state.FillOverprint = _state.StrokeOverprint;
        }
        if (gsDict.ContainsKey("op")) _state.FillOverprint = gsDict.ResolveBool(_page?.Document, "op");
        if (gsDict.ContainsKey("OPM")) _state.OverprintMode = (int)gsDict.ResolveNumber(_page?.Document, "OPM", 0);
        if (gsDict.ContainsKey("SA")) _state.StrokeAdjustment = gsDict.ResolveBool(_page?.Document, "SA", _state.StrokeAdjustment);
        // Table 58: /TR2 wins over /TR. A name (Identity, Default) leaves colours as they are.
        if ((gsDict.GetOptional("TR2") ?? gsDict.GetOptional("TR")) is { } transfer)
            _state.TransferFunction = Resolve(transfer) is { } function and (PdfDictionary or PdfArray) ? function : null;
        // §8.4.5 Table 58 /RI: the same parameter the `ri` operator sets (#2224).
        if (gsDict.ResolveName(_page?.Document, "RI") is { } ri)
            _state.RenderingIntent = Excise.Objects.ColorSpaces.PdfRenderingIntents.FromName(ri);

        // §8.4.5 Table 58: /Font [ <font-ref> <size> ] sets exactly the two text
        // state parameters `Tf` sets. SkiaRenderer implemented it and NEITHER
        // content parser did (#990), so for a producer that selects fonts
        // through `gs` the renderer drew one font while the text model measured
        // glyph widths and decoded codes through the previous one — wrong glyph
        // cells (the geometry redaction removes on) and the wrong /ToUnicode,
        // with no differential able to see it because both parsers were wrong
        // the same way. Implemented once, here, because there is now one place
        // for it to live.
        if (gsDict.ContainsKey("Font") && _page != null &&
            gsDict.ResolveArray(_page.Document, "Font") is { } fontEntry && fontEntry.Count >= 2 &&
            _page.Document.Resolve(fontEntry[0]) is PdfDictionary gsFont)
        {
            // The resource NAME is deliberately left alone: this font was
            // reached through the ExtGState, not through the /Font resource
            // dictionary, so it has no name to report.
            _fontExtGState = gsName;
            _fontSize = GetNumber(_page.Document.Resolve(fontEntry[1]));
            SelectFont(gsFont);
        }

        // §11.6.5.1: the mask group is drawn in the CTM in force at this gs, and with this
        // text state (#2432: pdftocairo and Ghostscript; mutool also applies text parameters
        // set between the gs and the paint). Captured after /Font, which this gs may also set.
        if (gsDict.ContainsKey("SMask"))
        {
            var smaskObj = gsDict.GetOptional("SMask");
            _state.SoftMask = smaskObj == null || Resolve(smaskObj) is PdfName { Value: "None" }
                ? null
                : new SoftMaskSetting(smaskObj, _state.CtmTransform, CaptureTextState());
            _state.HasSoftMask = _state.SoftMask != null;
        }
    }

    /// <summary>
    /// Everything <c>Tf</c> derives from the resolved font dictionary. All of it
    /// is a pure function of that dictionary, but <c>Tf</c> recurs constantly —
    /// every text block re-issues it — so recomputing it per call (re-parsing
    /// the /ToUnicode and CMap streams and the /W width table) was a large share
    /// of extraction cost (#600). Cached by font-dict reference:
    /// <c>PdfDocument.Resolve</c> returns a stable instance per object number,
    /// so the same font hits.
    /// </summary>
    internal readonly record struct FontState(
        Excise.Fonts.GlyphUnicodeDecoder Decoder,
        bool Is2ByteFont,
        bool IsCidFont,
        PdfDictionary? CidFontDict,
        Excise.Fonts.CidFontWidths? CidMetrics,
        bool IsVerticalWriting,
        Excise.Fonts.CidCMap? RegisteredEncodingCMap,
        IReadOnlyDictionary<int, string>? RegisteredCidToUnicode);


    private FontState CaptureFontState() => new(
        _decoder, _is2ByteFont, _isCidFont, _cidFontDict, _cidMetrics,
        _isVerticalWriting, _registeredEncodingCMap, _registeredCidToUnicode);

    private void ApplyFontState(in FontState s)
    {
        _decoder = s.Decoder;
        _is2ByteFont = s.Is2ByteFont;
        _isCidFont = s.IsCidFont;
        _cidFontDict = s.CidFontDict;
        _cidMetrics = s.CidMetrics;
        _isVerticalWriting = s.IsVerticalWriting;
        _registeredEncodingCMap = s.RegisteredEncodingCMap;
        _registeredCidToUnicode = s.RegisteredCidToUnicode;
    }

    private void LoadFont()
    {
        if (_page == null) return;
        SelectFont(ResolveFont(_fontName ?? ""));
    }

    /// <summary>
    /// Make <paramref name="font"/> the active font and derive everything that
    /// depends on it. Reached from <c>Tf</c> (by resource name) and from an
    /// ExtGState <c>/Font</c> entry (by direct reference, §8.4.5 Table 58) —
    /// two spellings of the same operation, sharing one implementation.
    /// </summary>
    private void SelectFont(PdfDictionary? font)
    {
        _currentFont = font;

        if (_currentFont != null && _fonts.FontStates.TryGetValue(_currentFont, out var cached))
        {
            ApplyFontState(cached);
            return;
        }

        LoadFontDerivedState();

        if (_currentFont != null)
            _fonts.FontStates[_currentFont] = CaptureFontState();
    }

    private void LoadFontDerivedState()
    {
        if (_page == null) return;

        _decoder = Excise.Fonts.GlyphUnicodeDecoder.None;
        _is2ByteFont = false;
        _isCidFont = false;
        _cidFontDict = null;
        _cidMetrics = null;
        _isVerticalWriting = false;
        _registeredEncodingCMap = null;
        _registeredCidToUnicode = null;

        if (_currentFont != null)
        {
            // Detect Type0 (composite) fonts
            var subtype = _currentFont.ResolveName(_page.Document, "Subtype");
            _is2ByteFont = subtype == "Type0";
            _isCidFont = _is2ByteFont;

            // Embedded /Encoding CMap streams and registered CMap names both
            // drive byte segmentation through the parsed CMap's codespace
            // ranges (mixed 1/2-byte widths, per-byte-range matched) and map
            // code→CID for width lookup and CID→Unicode decoding. The
            // renderer resolves /Encoding through the same helper (#515 #659
            // #2260).
            if (_is2ByteFont)
            {
                var encObj = _page.Document.Resolve(_currentFont.GetOptional("Encoding") ?? PdfNull.Instance);
                (_registeredEncodingCMap, _isVerticalWriting) = Excise.Fonts.Type0EncodingCMap.Resolve(encObj);

                // Type0 font: load descendant CID font. /DescendantFonts is an
                // INDIRECT REFERENCE in real producers' output, so it must be
                // resolved — the bare `is PdfArray` cast failed there, leaving
                // _cidMetrics null and every CID glyph on a default width
                // (#843/#980).
                var descendantFontsObj = _page.Document.Resolve(
                    _currentFont.GetOptional("DescendantFonts") ?? PdfNull.Instance);
                if (descendantFontsObj is PdfArray descendantFonts && descendantFonts.Count > 0)
                {
                    var descendantRef = descendantFonts[0];
                    var descendantResolved = _page.Document.Resolve(descendantRef);
                    if (descendantResolved is PdfDictionary cidFont)
                    {
                        _cidFontDict = cidFont;
                        ParseCidWidths();
                    }
                }
            }

            // The whole code→Unicode cascade (#981), cached per font
            // dictionary. It swallows a malformed /ToUnicode rather than
            // failing the content-stream parse (#345).
            _decoder = GetDecoder(_currentFont);

            // Registered CID→Unicode via the descendant's /CIDSystemInfo
            // ordering (#515): a /ToUnicode STREAM wins outright; /ToUnicode
            // /Identity-H|V means code == Unicode (which the WinAnsi fallback
            // reproduces for the codes CJK text uses); a registered-CMap-name
            // /ToUnicode (#715) contributes its ordering. First signal with a
            // shipped map wins.
            if (_is2ByteFont && !_decoder.HasToUnicodeStreamMap && !_decoder.ToUnicodeIsIdentityName)
            {
                _registeredCidToUnicode =
                    TryLoadOrderingMap(GetCidSystemInfoOrdering())
                    ?? TryLoadOrderingMap(GetEncodingNameOrdering())
                    ?? TryLoadOrderingMap(GetToUnicodeRegisteredOrdering());
            }
        }
    }

    /// <summary>
    /// The shared decode cascade for one font dictionary (#981), cached so a
    /// stream that re-selects the same /Font on every text block does not
    /// re-parse its CMaps and embedded program each time.
    /// </summary>
    private Excise.Fonts.GlyphUnicodeDecoder GetDecoder(PdfDictionary? font)
    {
        if (font == null || _page == null)
            return Excise.Fonts.GlyphUnicodeDecoder.None;
        if (_fonts.Decoders.TryGetValue(font, out var cached))
            return cached;
        var decoder = Excise.Fonts.GlyphUnicodeDecoder.Build(_page.Document.Resolve, font);
        _fonts.DecoderBuilds++;
        _fonts.Decoders[font] = decoder;
        return decoder;
    }

    /// <summary>The font's effective encoding (#2210), cached per /Font like the decoder.</summary>
    private Excise.Fonts.SimpleFontEncoding? GetSimpleEncoding(PdfDictionary font)
    {
        if (_fonts.SimpleEncodings.TryGetValue(font, out var cached))
            return cached;
        var encoding = Excise.Fonts.SimpleFontEncoding.Build(
            _page != null ? _page.Document.Resolve : static o => o, font);
        _fonts.SimpleEncodings[font] = encoding;
        return encoding;
    }

    private string? GetCidSystemInfoOrdering()
    {
        if (_cidFontDict == null || _page == null) return null;
        if (_cidFontDict.ResolveDictionary(_page.Document, "CIDSystemInfo") is not { } systemInfo)
            return null;
        return _page.Document.Resolve(systemInfo.GetOptional("Ordering") ?? PdfNull.Instance)
            is PdfString ordering ? ordering.Value : null;
    }

    private string? GetEncodingNameOrdering()
    {
        if (_currentFont == null || _page == null) return null;
        return _page.Document.Resolve(_currentFont.GetOptional("Encoding") ?? PdfNull.Instance)
            is PdfName encName ? Excise.Fonts.PredefinedCMapProvider.GetOrderingForEncodingCMap(encName.Value) : null;
    }

    private string? GetToUnicodeRegisteredOrdering()
    {
        if (_currentFont == null || _page == null) return null;
        return _page.Document.Resolve(_currentFont.GetOptional("ToUnicode") ?? PdfNull.Instance)
            is PdfName name ? Excise.Fonts.PredefinedCMapProvider.GetOrderingForEncodingCMap(name.Value) : null;
    }

    private static IReadOnlyDictionary<int, string>? TryLoadOrderingMap(string? ordering)
        => ordering == null ? null : Excise.Fonts.PredefinedCMapProvider.TryGetCidToUnicodeMap(ordering);

    private void ParseCidWidths()
    {
        if (_cidFontDict == null) return;

        // /DW, /W, /DW2, /W2 via the shared hardened parser (§9.7.4.3, #515).
        if (_fonts.CidMetrics.TryGetValue(_cidFontDict, out var cached))
        {
            _cidMetrics = cached;
            return;
        }
        _cidMetrics = Excise.Fonts.CidFontWidths.Parse(
            _cidFontDict,
            _page != null ? _page.Document.Resolve : null);
        _fonts.CidMetrics[_cidFontDict] = _cidMetrics;
    }

    /// <summary>
    /// Glyph width in 1000ths of an em. Until #980 the parser copy of this
    /// stopped after /Widths, so a Type0 font with no metrics, a
    /// /MissingWidth, and every non-embedded standard-14 font fell to a flat
    /// 600 default while the extractor used real metrics.
    /// </summary>
    /// <summary>
    /// #1102 — advance width (1000ths of em) for <paramref name="charCode"/>
    /// from the embedded TrueType program in <paramref name="fontDescriptor"/>,
    /// or 0 when there is no /FontFile2, it will not parse, or the glyph is not
    /// found. Parsed program cached per descriptor.
    /// </summary>
    private double EmbeddedTrueTypeAdvance(PdfDictionary fontDescriptor, int charCode)
    {
        if (!_embeddedTtfCache.TryGetValue(fontDescriptor, out var ttf))
        {
            ttf = null;
            try
            {
                var ffObj = _page != null
                    ? _page.Document.Resolve(fontDescriptor.GetOptional("FontFile2") ?? PdfNull.Instance)
                    : fontDescriptor.GetOptional("FontFile2");
                if (ffObj is PdfStream ff)
                    ttf = Excise.Fonts.TrueTypeFontFile.Parse(ff.DecodedData);
            }
            // An unparseable program means no embedded advance, as the summary says.
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { ttf = null; }
            _embeddedTtfCache[fontDescriptor] = ttf;
        }
        if (ttf == null || ttf.UnitsPerEm == 0) return 0;

        // Map the code to a glyph. Prefer the decoded Unicode (honours
        // /Encoding and /ToUnicode); fall back to the raw code, which is right
        // for symbolic (1,0)/(3,0) cmaps and for ASCII under WinAnsi.
        var gid = 0;
        var uni = _decoder.Decode(charCode, charCode, _registeredCidToUnicode);
        if (!string.IsNullOrEmpty(uni)) gid = ttf.GidForCodepoint(char.ConvertToUtf32(uni, 0));
        if (gid == 0) gid = ttf.GidForCodepoint(charCode);
        if (gid == 0) return 0;

        return ttf.AdvanceWidth(gid) * 1000.0 / ttf.UnitsPerEm;
    }

    /// <summary>
    /// #1148 — advance width (1000ths of em) for <paramref name="charCode"/>
    /// from the embedded CFF/OpenType-CFF program in
    /// <paramref name="fontDescriptor"/> (/FontFile3), or 0 when there is no
    /// /FontFile3, it will not parse, the CFF is CID-keyed, or the glyph is not
    /// found. Parsed program cached per descriptor. The TrueType twin
    /// (<see cref="EmbeddedTrueTypeAdvance"/>) maps a code to a glyph through the
    /// program's cmap; a CFF has none, so the code is decoded to Unicode and
    /// then to a glyph NAME (§9.6.6 / the Adobe Glyph List), which the CFF
    /// charset resolves to a gid.
    /// </summary>
    private double EmbeddedCffAdvance(PdfDictionary fontDescriptor, int charCode)
    {
        if (!_embeddedCffCache.TryGetValue(fontDescriptor, out var cff))
        {
            cff = null;
            try
            {
                var ffObj = _page != null
                    ? _page.Document.Resolve(fontDescriptor.GetOptional("FontFile3") ?? PdfNull.Instance)
                    : fontDescriptor.GetOptional("FontFile3");
                if (ffObj is PdfStream ff)
                    cff = Excise.Fonts.CffParser.Parse(ff.DecodedData);
            }
            // An unparseable program means no embedded advance, as the summary says.
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { cff = null; }
            // A CID-keyed CFF has no glyph names to map a simple code through,
            // and its advances are unreachable on this path anyway (the 2-byte
            // /W+/DW branch of GetCharWidth returns first). Cache it as absent so
            // it is not re-parsed. Explicit intent, not the only guard —
            // GlyphNameToIndex is empty for CID-keyed fonts regardless.
            if (cff != null && cff.IsCidKeyed)
                cff = null;
            _embeddedCffCache[fontDescriptor] = cff;
        }
        if (cff == null || cff.UnitsPerEm <= 0) return 0;

        // Map the code to a glyph NAME. CFF has no cmap: decode the code to
        // Unicode (honours /Encoding and /ToUnicode), invert to an AGL glyph
        // name, else fall back to the algorithmic uniXXXX name — then let the
        // font's own charset (GlyphNameToIndex) resolve the gid. Any miss falls
        // to 0, never to a guessed width.
        var uni = _decoder.Decode(charCode, charCode, _registeredCidToUnicode);
        if (string.IsNullOrEmpty(uni)) return 0;
        var cp = char.ConvertToUtf32(uni, 0);
        // A code that decodes to more than one code point (a ligature like
        // "fi") names no single glyph — resolving the first code point would
        // return f's advance for the fi cell. Return 0 (no rung) rather than a
        // confidently-wrong width.
        if (uni.Length != (cp > 0xFFFF ? 2 : 1)) return 0;

        var gid = 0;
        var name = Excise.Fonts.AdobeGlyphList.ToGlyphName(cp);
        if (name != null) cff.GlyphNameToIndex.TryGetValue(name, out gid);
        if (gid == 0 && cp <= 0xFFFF) cff.GlyphNameToIndex.TryGetValue($"uni{cp:X4}", out gid);
        if (gid == 0) return 0; // gid 0 is .notdef — treat as a miss.

        return cff.AdvanceWidth(gid) * 1000.0 / cff.UnitsPerEm;
    }

    /// <summary>
    /// #1103 — the factor that turns a Type3 glyph-space /Widths value into the
    /// 1000ths-of-an-em convention the rest of <see cref="GetCharWidth"/> uses,
    /// i.e. <c>FontMatrix[0] * 1000</c>. Returns 1.0 (a no-op) for any non-Type3
    /// font, and for the ubiquitous <c>/FontMatrix [0.001 0 0 0.001 0 0]</c>
    /// where the factor is exactly 1. Any other matrix — Type3 fonts exist so a
    /// producer can pick its own glyph space — scaled the advance wrong before
    /// this, by the matrix's scale factor, in the letter model redaction trusts.
    /// The renderer already honoured it (RenderContext.Text.cs
    /// MapType3GlyphSpaceAdvance); this closes the half that did not.
    /// </summary>
    private double Type3WidthScale(PdfDictionary font)
    {
        if (_type3WidthScaleCache.TryGetValue(font, out var cached))
            return cached;

        double scale = 1.0;
        if (font.ResolveName(_page?.Document, "Subtype") == "Type3")
        {
            // /FontMatrix is a direct array on the font dictionary; default per
            // §9.6.5 is [0.001 0 0 0.001 0 0]. The x-advance of the glyph-space
            // vector (w, 0) mapped through the matrix is a*w, so the horizontal
            // scale is a = FontMatrix[0]. A degenerate all-zero matrix keeps the
            // 0.001 default rather than collapsing every advance to 0, matching
            // the renderer.
            var fmObj = _page != null
                ? _page.Document.Resolve(font.GetOptional("FontMatrix") ?? PdfNull.Instance)
                : font.GetOptional("FontMatrix");
            double a = 0.001;
            if (fmObj is PdfArray fm && fm.Count >= 6)
            {
                var a0 = fm.NumberAt(0, _page?.Document);
                bool allZero = true;
                for (int i = 0; i < 6 && allZero; i++)
                    if (fm.NumberAt(i, _page?.Document) != 0) allZero = false;
                if (!allZero) a = a0;
            }
            scale = a * 1000.0;
        }

        _type3WidthScaleCache[font] = scale;
        return scale;
    }

    /// <summary>
    /// #1190 — the vertical mirror of <see cref="Type3WidthScale"/>: the glyph
    /// cell's ascent is scaled by FontMatrix[3] (the y-scale, d term) times the
    /// font's glyph-space em, so a Type3 glyph's height matches a normal font.
    /// 1.0 (no-op) for non-Type3 and for [0.001 0 0 0.001 0 0].
    /// The usual matrix maps 1000 glyph units to one text unit. A matrix such as
    /// [1 0 0 1 0 0] does not: those fonts draw in units near the glyph box, and
    /// multiplying by 1000 made each letter box about 240 points tall (#2804).
    /// </summary>
    private double Type3HeightScale(PdfDictionary? font)
    {
        if (font == null) return 1.0;
        if (_type3HeightScaleCache.TryGetValue(font, out var cached)) return cached;
        double scale = 1.0;
        if (font.ResolveName(_page?.Document, "Subtype") == "Type3")
        {
            var fmObj = _page != null
                ? _page.Document.Resolve(font.GetOptional("FontMatrix") ?? PdfNull.Instance)
                : font.GetOptional("FontMatrix");
            double d = 0.001;
            if (fmObj is PdfArray fm && fm.Count >= 6)
            {
                bool allZero = true;
                for (int i = 0; i < 6 && allZero; i++)
                    if (fm.NumberAt(i, _page?.Document) != 0) allZero = false;
                if (!allZero) d = fm.NumberAt(3, _page?.Document);
            }
            scale = d * Type3GlyphEm(font, d);
        }
        _type3HeightScaleCache[font] = scale;
        return scale;
    }

    /// <summary>
    /// Glyph-space height of one em. 1000 when the font matrix is the usual
    /// thousandth; otherwise the <c>/FontBBox</c> height when the file states one. Where it is empty
    /// or can't be ([0 0 1 -1] from TeX), the widest letter is taken for the em: a letter box that is
    /// next to nothing high is one an area redaction misses.
    /// </summary>
    private double Type3GlyphEm(PdfDictionary font, double matrixY)
    {
        if (Math.Abs(matrixY * 1000.0 - 1.0) <= 0.5)
            return 1000.0;

        // The widest letter, in units of the glyph's height. Widths are measured along x
        // (Type3WidthScale: FontMatrix a, in thousandths).
        double widest = 0;
        var widthsObj = _page != null
            ? _page.Document.Resolve(font.GetOptional("Widths") ?? PdfNull.Instance)
            : font.GetOptional("Widths");
        if (widthsObj is PdfArray widths && matrixY != 0)
        {
            for (int i = 0; i < widths.Count; i++)
                widest = Math.Max(widest, Math.Abs(widths.NumberAt(i, _page?.Document)));
            widest *= Math.Abs(Type3WidthScale(font)) / 1000.0 / Math.Abs(matrixY);
            if (!double.IsFinite(widest)) widest = 0;
        }

        var boxObj = _page != null
            ? _page.Document.Resolve(font.GetOptional("FontBBox") ?? PdfNull.Instance)
            : font.GetOptional("FontBBox");
        if (boxObj is PdfArray box && box.Count >= 4)
        {
            double height = Math.Abs(box.NumberAt(3, _page?.Document) - box.NumberAt(1, _page?.Document));
            if (height > 0 && (widest == 0 || (height >= widest / 10 && height <= widest * 10)))
                return height;
        }
        return widest > 0 ? widest : 1000.0;
    }

    /// <summary>
    /// The /BaseFont whose standard-14 metrics price a simple font with no
    /// /Widths: its own name when it is one of the 14 or carries a font
    /// program, else the face a reader substitutes for it
    /// (<see cref="Excise.Fonts.SubstituteStandardFace"/>). Cached per font dictionary.
    /// </summary>
    private string? MetricsBaseFont(PdfDictionary font, PdfDictionary? descriptor)
    {
        if (_metricsBaseFontCache.TryGetValue(font, out var cached))
            return cached;

        var baseFont = font.ResolveName(_page?.Document, "BaseFont");
        var name = baseFont;
        if (baseFont != null
            && !Excise.Fonts.SimpleFontWidths.HasStandardMetrics(baseFont)
            && font.ResolveName(_page?.Document, "Subtype") != "Type3"
            && (descriptor == null || !HasFontProgram(descriptor)))
        {
            name = Excise.Fonts.SubstituteStandardFace.For(
                baseFont, descriptor, _page != null ? _page.Document.Resolve : static o => o);
        }

        _metricsBaseFontCache[font] = name;
        return name;
    }

    private static bool HasFontProgram(PdfDictionary descriptor)
        => descriptor.GetOptional("FontFile") != null
           || descriptor.GetOptional("FontFile2") != null
           || descriptor.GetOptional("FontFile3") != null;

    /// <summary>
    /// Whether the current font fixes its own advances: a composite font (/W, /DW), a
    /// /Widths array, an embedded program, or one of the standard 14, whose AFM widths
    /// the metric-compatible substitutes share, also when it is missing from the
    /// resources but named as one (#2435). False for any other missing font, or for a
    /// non-embedded, non-standard font with no /Widths: the walker then prices glyphs by a guessed face (or 600), which a reader drawing a
    /// different substitute does not follow inside a string (#2386 step 4, #2417).
    /// </summary>
    internal bool FontFixesAdvances
    {
        get
        {
            if (_is2ByteFont) return true;
            if (_currentFont == null) return Excise.Fonts.SimpleFontWidths.HasStandardMetrics(_fontName ?? "");
            if (_currentFont.GetOptional("Widths") is not null and not PdfNull) return true;
            var descriptor = _page != null
                ? _currentFont.ResolveDictionary(_page.Document, "FontDescriptor")
                : _currentFont.GetDirectDictionaryOrNull("FontDescriptor");
            if (descriptor != null && HasFontProgram(descriptor)) return true;
            return Excise.Fonts.SimpleFontWidths.HasStandardMetrics(_currentFont.ResolveName(_page?.Document, "BaseFont"));
        }
    }

    // Glyph procedure -> its leading wx, for this walk. Not shared across walks: a
    // redaction can rewrite a procedure's bytes between them.
    private Dictionary<PdfStream, double?>? _type3LeadingWx;

    /// <summary>
    /// The glyph-space advance of <paramref name="charCode"/> in a Type 3 font with no
    /// <c>/Widths</c>: its procedure's <c>d0</c>/<c>d1</c> wx, else <c>/MissingWidth</c>
    /// (default 0), as the renderer advances it.
    /// </summary>
    private double Type3ProcedureAdvance(int charCode)
    {
        if (TryGetType3CharProc(charCode, out var charProc))
        {
            _type3LeadingWx ??= new Dictionary<PdfStream, double?>(ReferenceEqualityComparer.Instance);
            if (!_type3LeadingWx.TryGetValue(charProc, out var wx))
                _type3LeadingWx[charProc] = wx = Excise.Content.Type3GlyphWidths.LeadingWx(charProc, _page, _cancellationToken);
            if (wx is { } advance)
                return advance;
        }

        var descriptor = _page != null
            ? _currentFont!.ResolveDictionary(_page.Document, "FontDescriptor")
            : _currentFont!.GetDirectDictionaryOrNull("FontDescriptor");
        return descriptor?.ResolveNumber(_page?.Document, "MissingWidth", 0) ?? 0;
    }

    private double GetCharWidth(int charCode)
    {
        // Type 0 / CIDFont: /W with the /DW fallback (§9.7.4.3).
        if (_is2ByteFont)
            return _cidMetrics?.GetWidth(charCode) ?? Excise.Fonts.CidFontWidths.SpecDefaultWidth;

        if (_currentFont != null)
        {
            // /Widths is an indirect reference in TeX/dvips PDFs — resolve it,
            // or the cast fails and glyph widths collapse to the 600 default
            // (#843).
            var widthsObj = _page is { } page
                ? page.Document.Resolve(_currentFont.GetOptional("Widths") ?? PdfNull.Instance)
                : _currentFont.GetOptional("Widths");
            if (widthsObj is PdfArray widths)
            {
                var firstChar = _currentFont.ResolveInt(_page?.Document, "FirstChar", 0);
                var lastChar = _currentFont.ResolveInt(_page?.Document, "LastChar", 255);

                if (charCode >= firstChar && charCode <= lastChar)
                {
                    var index = charCode - (long)firstChar;
                    // An entry may be an indirect reference (legal); one that is
                    // not a number after resolving falls through to /MissingWidth
                    // below, the width §9.2.4 gives a code /Widths does not
                    // describe, instead of a raw InvalidCastException (#2299).
                    var entry = index < widths.Count ? widths[(int)index] : null;
                    if (entry != null && _page != null)
                        entry = _page.Document.Resolve(entry);
                    if (entry.TryGetNumber(out var width))
                        // #1103: Type3 /Widths are glyph-space; scale through
                        // /FontMatrix. No-op (×1) for every other font type and
                        // for the default 0.001 matrix.
                        return width * Type3WidthScale(_currentFont);
                }

                // §9.2.4: a font WITH /Widths gives every code outside it the
                // descriptor's /MissingWidth, whose default is 0 (rule 7). The
                // program, standard-14 and 600 fallbacks below are for fonts
                // with no /Widths at all; reaching them here gave an undefined
                // code (pdf.js Type3WordSpacing's space) 600 units where every
                // reference advances 0 (#2184).
                var descriptor = _page != null
                    ? _currentFont.ResolveDictionary(_page.Document, "FontDescriptor")
                    : _currentFont.GetDirectDictionaryOrNull("FontDescriptor");
                return (descriptor?.ResolveNumber(_page?.Document, "MissingWidth", 0) ?? 0) * Type3WidthScale(_currentFont);
            }

            // A Type 3 font with no /Widths at all (Table 110 requires them) advances by the
            // glyph procedure's own d0/d1 wx, as the renderer draws it and Ghostscript does
            // (mutool and pdftocairo each guess differently). The fallbacks below are for
            // fonts with a program or a face; a Type 3 font has neither (#2434).
            if (_currentFont.ResolveName(_page?.Document, "Subtype") == "Type3")
                return Type3ProcedureAdvance(charCode) * Type3WidthScale(_currentFont);

            // #1050: RESOLVE. /FontDescriptor is almost ALWAYS an indirect
            // reference in real files -- it is a shared object by design -- so
            // the non-resolving read returned null essentially always, and
            // /MissingWidth was never applied. Every undefined glyph advanced
            // by 0 instead of the font's stated default width, which shifts
            // every subsequent glyph on the line and therefore shifts the
            // geometry redaction matches against.
            var fontDescriptor = _page != null
                ? _currentFont.ResolveDictionary(_page.Document, "FontDescriptor")
                : _currentFont.GetDirectDictionaryOrNull("FontDescriptor");

            // #1102: the embedded font program is the authoritative width for a
            // font with no /Widths -- consulted BEFORE /MissingWidth (a blanket
            // default) and the standard-14 guess. #1102 covers simple TrueType
            // (/FontFile2); #1148 adds CFF/OpenType-CFF (/FontFile3).
            if (fontDescriptor != null)
            {
                var embedded = EmbeddedTrueTypeAdvance(fontDescriptor, charCode);
                if (embedded > 0) return embedded;

                // #1148: the /FontFile3 (CFF) rung. Placement AFTER the /Widths
                // and /FontFile2 reads keeps every already-resolved path
                // byte-identical -- a descriptor with no /FontFile3 caches null
                // and returns 0 here.
                var embeddedCff = EmbeddedCffAdvance(fontDescriptor, charCode);
                if (embeddedCff > 0) return embeddedCff;
            }

            // The standard-14 AFM width of the glyph the font's effective
            // encoding names (#2210; /MissingWidth only with no name, #2417): one rule, shared with
            // the renderer's width table (#2216). A non-embedded font that is
            // not one of the 14 is priced by the face readers substitute for
            // it, not a flat 600 (SubstituteStandardFace).
            return Excise.Fonts.SimpleFontWidths.WithoutWidthsArray(
                MetricsBaseFont(_currentFont, fontDescriptor),
                fontDescriptor?.ResolveNumber(_page?.Document, "MissingWidth", 0) ?? 0,
                GetSimpleEncoding(_currentFont),
                charCode);
        }

        // #2435: a Tf name in no /Resources (form-field appearances with an empty
        // /Resources often say /Helvetica 12 Tf). The renderer draws the named
        // standard-14 face for such a name, so price it by that face's metrics.
        if (Excise.Fonts.SimpleFontWidths.HasStandardMetrics(_fontName ?? ""))
            return Excise.Fonts.SimpleFontWidths.WithoutWidthsArray(_fontName ?? "", 0, null, charCode);

        return 600; // Default width
    }

    #endregion
}
