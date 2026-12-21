using Excise.Core.Content;
using Excise.Core.Primitives;
using Excise.Rendering.Transparency;

namespace Excise.Rendering;

internal partial class RenderContext
{
    /// <summary>
    /// Executes one already-parsed operator against this render context. There is one
    /// ordered stream walk and one execution entry point: family handlers below share
    /// this context's graphics, text, path, resource, and canvas authority.
    /// </summary>
    private void ExecuteContentOperator(ContentOperator op)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var route = ContentOperatorRoute.Resolve(op.Name);
        // The walker's operand window (#2125): the last n of a fixed arity, a
        // text show's last string. Reading from the front drew `(Junk)` for
        // `(Junk) (Hello) Tj`, where redaction, mutool and poppler all see Hello.
        var operands = op.ExecutedOperands;

        // Ordering is semantic, not organizational:
        // 1. Cancellation is observed before any operator can mutate render state.
        // 2. BMC/BDC/EMC always update scope, even while their enclosing optional
        //    content is hidden, so hidden-depth accounting cannot become unbalanced.
        // 3. Optional-content paint suppression can discard a pending paint path.
        // 4. The Type 3 clip-only pass drops shading, whose coverage is not a path.
        // 5. An uncolored Type 3 glyph ignores every color-family operator.
        // 6. Surviving operators enter exactly one reviewed family handler.
        if (route.IsMarkedContentScope)
        {
            ExecuteMarkedContentOperator(route.Kind, op);
            return;
        }

        if (IsOptionalContentSuppressed && SuppressHiddenOptionalContentPaint(route.Kind))
        {
            // #2088: under the extended view a form drawn inside hidden content is still
            // walked, paint suppressed, because its unbalanced marked content can end the
            // hidden span under one reading, and then some viewer paints what follows.
            if (_options.ShowExtendedOptionalContent
                && route.Kind == ContentOperatorKind.PaintXObject && operands.Count >= 1)
                WalkFormXObjectInHiddenContent(Name(operands, 0));
            return;
        }

        if (_type3ClipOnlyPass && route.Kind == ContentOperatorKind.PaintShading)
            return;

        if (_type3GlyphColorLocked && route.IsColorSetting)
            return;

        switch (route.Family)
        {
            case ContentOperatorFamily.MarkedContent:
                ExecuteMarkedContentOperator(route.Kind, op);
                break;
            case ContentOperatorFamily.GraphicsState:
                ExecuteGraphicsStateOperator(route.Kind, op);
                break;
            case ContentOperatorFamily.Color:
                // Inside an uncoloured (PaintType 2) tiling pattern the cell
                // has no colour of its own (§8.7.3.3) -- the tint from the
                // selecting `scn` is already in the state, and any colour
                // operator the cell emits is a spec violation that gs and
                // mutool both ignore. See GraphicsState.SuppressColorOperators
                // (#1373).
                if (!_state.SuppressColorOperators)
                    ExecuteColorOperator(route.Kind, operands);
                break;
            case ContentOperatorFamily.Path:
                ExecutePathOperator(route.Kind, operands);
                break;
            case ContentOperatorFamily.Text:
                ExecuteTextOperator(route.Kind, operands);
                break;
            case ContentOperatorFamily.Resource:
                ExecuteResourceOperator(route.Kind, operands);
                break;
            case ContentOperatorFamily.XObjectImage:
                ExecuteXObjectImageOperator(route.Kind, op);
                break;
            case ContentOperatorFamily.Type3:
                ExecuteType3Operator(route.Kind, op);
                break;
            case ContentOperatorFamily.Compatibility:
            case ContentOperatorFamily.Unknown:
            default:
                // Compatibility and unknown operators intentionally have no visual
                // effect. Keeping them routed preserves the old tolerant behavior.
                break;
        }
    }

    private void ExecuteMarkedContentOperator(ContentOperatorKind kind, ContentOperator op)
    {
        switch (kind)
        {
            case ContentOperatorKind.BeginMarkedContent:
                BeginMarkedContent(visible: true);
                break;
            case ContentOperatorKind.BeginMarkedContentWithProperties:
                BeginMarkedContent(ResolveMarkedContentVisibility(op));
                break;
            case ContentOperatorKind.EndMarkedContent:
                EndMarkedContent();
                break;
            case ContentOperatorKind.MarkedContentPoint:
            case ContentOperatorKind.MarkedContentPointWithProperties:
                // Structural point with no visual effect.
                break;
        }
    }

    private void ExecuteGraphicsStateOperator(ContentOperatorKind kind, ContentOperator op)
    {
        var operands = op.ExecutedOperands;
        switch (kind)
        {
            case ContentOperatorKind.SaveGraphicsState:
                SaveState();
                break;
            case ContentOperatorKind.RestoreGraphicsState:
                RestoreState();
                break;
            case ContentOperatorKind.ConcatenateMatrix:
                if (operands.Count >= 6)
                    ApplyTransform(op);
                break;
            case ContentOperatorKind.SetLineWidth:
                if (operands.Count >= 1)
                    _state.LineWidth = Number(operands, 0);
                break;
            case ContentOperatorKind.SetLineCap:
                if (operands.Count >= 1)
                    _state.LineCap = (int)Number(operands, 0);
                break;
            case ContentOperatorKind.SetLineJoin:
                if (operands.Count >= 1)
                    _state.LineJoin = (int)Number(operands, 0);
                break;
            case ContentOperatorKind.SetMiterLimit:
                if (operands.Count >= 1)
                    _state.MiterLimit = (float)Number(operands, 0);
                break;
            case ContentOperatorKind.SetDashPattern:
                SetDashPattern(operands.Count > 0 ? operands[0] as PdfArray : null, Number(operands, 1));
                break;
            case ContentOperatorKind.SetRenderingIntent:
                if (operands.Count >= 1 && operands[0] is PdfName intentName)
                    SetRenderingIntent(Excise.Core.ColorSpaces.PdfRenderingIntents.FromName(intentName.Value));
                break;
            case ContentOperatorKind.SetFlatness:
                // Flatness tolerance has no effect on rendering for now.
                break;
        }
    }

    private void ExecuteColorOperator(ContentOperatorKind kind, IReadOnlyList<PdfObject> operands)
    {
        switch (kind)
        {
            case ContentOperatorKind.SetFillGray:
                if (operands.Count >= 1)
                {
                    _state.FillColor = GrayToColor(Number(operands, 0));
                    _state.FillColorSpace = "DeviceGray";
                    _state.FillDeviceCmyk = null;
                    _state.FillPatternName = null;
                }
                break;
            case ContentOperatorKind.SetStrokeGray:
                if (operands.Count >= 1)
                {
                    _state.StrokeColor = GrayToColor(Number(operands, 0));
                    _state.StrokeColorSpace = "DeviceGray";
                    _state.StrokePatternName = null;
                    _state.StrokeDeviceCmyk = null;
                }
                break;
            case ContentOperatorKind.SetFillRgb:
                if (operands.Count >= 3)
                {
                    _state.FillColor = RgbToColor(
                        Number(operands, 0),
                        Number(operands, 1),
                        Number(operands, 2));
                    _state.FillColorSpace = "DeviceRGB";
                    _state.FillDeviceCmyk = null;
                    _state.FillPatternName = null;
                }
                break;
            case ContentOperatorKind.SetStrokeRgb:
                if (operands.Count >= 3)
                {
                    _state.StrokeColor = RgbToColor(
                        Number(operands, 0),
                        Number(operands, 1),
                        Number(operands, 2));
                    _state.StrokeColorSpace = "DeviceRGB";
                    _state.StrokePatternName = null;
                    _state.StrokeDeviceCmyk = null;
                }
                break;
            case ContentOperatorKind.SetFillCmyk:
                if (operands.Count >= 4)
                {
                    var color = new DeviceCmykColor(
                        Number(operands, 0),
                        Number(operands, 1),
                        Number(operands, 2),
                        Number(operands, 3));
                    _state.FillColor = DeviceCmykToColor(color);
                    _state.FillColorSpace = "DeviceCMYK";
                    _state.FillDeviceCmyk = color;
                    _state.FillPatternName = null;
                }
                break;
            case ContentOperatorKind.SetStrokeCmyk:
                if (operands.Count >= 4)
                {
                    var color = new DeviceCmykColor(
                        Number(operands, 0),
                        Number(operands, 1),
                        Number(operands, 2),
                        Number(operands, 3));
                    _state.StrokeColor = DeviceCmykToColor(color);
                    _state.StrokeColorSpace = "DeviceCMYK";
                    _state.StrokePatternName = null;
                    _state.StrokeDeviceCmyk = color;
                }
                break;
            case ContentOperatorKind.SetStrokeColorSpace:
                if (operands.Count >= 1)
                {
                    _state.StrokeColorSpace = Name(operands, 0);
                    if (IsPatternColorSpace(_state.StrokeColorSpace))
                        _state.StrokePatternName = NoPattern;
                    else if (InitialColorOperands(_state.StrokeColorSpace) is { } initialStroke)
                        SetStrokingColor(initialStroke);
                }
                break;
            case ContentOperatorKind.SetFillColorSpace:
                if (operands.Count >= 1)
                {
                    _state.FillColorSpace = Name(operands, 0);
                    if (IsPatternColorSpace(_state.FillColorSpace))
                        _state.FillPatternName = NoPattern;
                    else if (InitialColorOperands(_state.FillColorSpace) is { } initialFill)
                        SetNonStrokingColor(initialFill);
                }
                break;
            case ContentOperatorKind.SetStrokeColor:
            case ContentOperatorKind.SetStrokeColorExtended:
                SetStrokingColor(operands);
                break;
            case ContentOperatorKind.SetFillColor:
            case ContentOperatorKind.SetFillColorExtended:
                SetNonStrokingColor(operands);
                break;
        }
    }

    private void ExecutePathOperator(ContentOperatorKind kind, IReadOnlyList<PdfObject> operands)
    {
        switch (kind)
        {
            case ContentOperatorKind.MoveTo:
                if (operands.Count >= 2)
                    MoveTo(Number(operands, 0), Number(operands, 1));
                break;
            case ContentOperatorKind.LineTo:
                if (operands.Count >= 2)
                    LineTo(Number(operands, 0), Number(operands, 1));
                break;
            case ContentOperatorKind.CurveTo:
                if (operands.Count >= 6)
                    CurveTo(
                        Number(operands, 0), Number(operands, 1),
                        Number(operands, 2), Number(operands, 3),
                        Number(operands, 4), Number(operands, 5));
                break;
            case ContentOperatorKind.CurveToV:
                if (operands.Count >= 4)
                    CurveToV(
                        Number(operands, 0), Number(operands, 1),
                        Number(operands, 2), Number(operands, 3));
                break;
            case ContentOperatorKind.CurveToY:
                if (operands.Count >= 4)
                    CurveToY(
                        Number(operands, 0), Number(operands, 1),
                        Number(operands, 2), Number(operands, 3));
                break;
            case ContentOperatorKind.ClosePath:
                ClosePath();
                break;
            case ContentOperatorKind.Rectangle:
                if (operands.Count >= 4)
                    Rectangle(
                        Number(operands, 0), Number(operands, 1),
                        Number(operands, 2), Number(operands, 3));
                break;
            case ContentOperatorKind.StrokePath:
                StrokePath();
                break;
            case ContentOperatorKind.CloseAndStrokePath:
                ClosePath();
                StrokePath();
                break;
            case ContentOperatorKind.FillPath:
            case ContentOperatorKind.FillPathLegacy:
                FillPath(false);
                break;
            case ContentOperatorKind.FillPathEvenOdd:
                FillPath(true);
                break;
            case ContentOperatorKind.FillAndStrokePath:
                FillAndStroke(false);
                break;
            case ContentOperatorKind.FillAndStrokePathEvenOdd:
                FillAndStroke(true);
                break;
            case ContentOperatorKind.CloseFillAndStrokePath:
                ClosePath();
                FillAndStroke(false);
                break;
            case ContentOperatorKind.CloseFillAndStrokePathEvenOdd:
                ClosePath();
                FillAndStroke(true);
                break;
            case ContentOperatorKind.EndPath:
                ApplyPendingClipToCurrentPath();
                _currentPath?.Dispose();
                _currentPath = null;
                break;
            case ContentOperatorKind.ClipPath:
                SetClippingPath(false);
                break;
            case ContentOperatorKind.ClipPathEvenOdd:
                SetClippingPath(true);
                break;
        }
    }

    /// <summary>
    /// The text-positioning and text-showing operators, which §9.4.1 permits
    /// only inside a <c>BT</c> … <c>ET</c> text object — and which a
    /// non-conformant file nonetheless emits outside one.
    /// </summary>
    private static bool RequiresTextObject(ContentOperatorKind kind) => kind is
        ContentOperatorKind.MoveText or
        ContentOperatorKind.MoveTextAndSetLeading or
        ContentOperatorKind.SetTextMatrix or
        ContentOperatorKind.MoveToNextTextLine or
        ContentOperatorKind.ShowText or
        ContentOperatorKind.ShowTextArray or
        ContentOperatorKind.MoveToNextLineAndShowText or
        ContentOperatorKind.SetSpacingMoveAndShowText;

    private void ExecuteTextOperator(ContentOperatorKind kind, IReadOnlyList<PdfObject> operands)
    {
        // #1382 — open an implicit text object when a positioning or showing
        // operator arrives outside one. §9.4.1 defines a text object as
        // BT … ET and such a file is NON-CONFORMANT, so drawing nothing was
        // defensible; but the author's intent is unambiguous (every operand is
        // present, nothing is invented), mutool and Poppler both recover it,
        // and excise's OWN text extractor already does — ContentStreamWalker
        // never gated on BT, so `excise text` returned the strings for a page
        // the renderer left blank. Measured on a minimal no-BT/ET fixture at
        // 150 dpi: excise 0 inked px, mutool 3557, pdftocairo 3668, while
        // `excise text` printed the string the whole time. Closing that gap
        // makes the renderer agree with the one state machine rather than
        // diverging from it.
        //
        // Deliberately NOT triggered by Tf/Tc/Tw/Tz/TL/Tr/Ts: those legally
        // appear BETWEEN text objects in well-formed files and must stay inert,
        // or every ordinary page would open a spurious block.
        //
        // The implicit object does NOT reset the text and line matrices: only
        // BT does (§9.4.1). After `ET`, `0 -40 Td (B) Tj` steps from the line
        // matrix the last text object left, as the walker, mutool and poppler
        // all place it; resetting to identity drew B off the page (#2125).
        //
        // This is structural lenience only. It changes no buffer arithmetic and
        // no component count, which is what keeps it safe; lenience about
        // geometry is how recovery turns into a memory-safety bug (#1383).
        if (!_inTextBlock && RequiresTextObject(kind))
            OpenImplicitTextObject();

        switch (kind)
        {
            case ContentOperatorKind.BeginText:
                BeginText();
                break;
            case ContentOperatorKind.EndText:
                EndText();
                break;
            case ContentOperatorKind.SetTextFont:
                if (operands.Count >= 2)
                    SetFont(Name(operands, 0), Number(operands, 1));
                break;
            case ContentOperatorKind.MoveText:
                if (operands.Count >= 2)
                    TextMove(Number(operands, 0), Number(operands, 1));
                break;
            case ContentOperatorKind.MoveTextAndSetLeading:
                if (operands.Count >= 2)
                {
                    _textState.TextLeading = -(float)Number(operands, 1);
                    TextMove(Number(operands, 0), Number(operands, 1));
                }
                break;
            case ContentOperatorKind.SetTextMatrix:
                if (operands.Count >= 6)
                    SetTextMatrix(
                        Number(operands, 0), Number(operands, 1),
                        Number(operands, 2), Number(operands, 3),
                        Number(operands, 4), Number(operands, 5));
                break;
            case ContentOperatorKind.MoveToNextTextLine:
                TextNewLine();
                break;
            case ContentOperatorKind.SetCharacterSpacing:
                if (operands.Count >= 1)
                    _textState.CharSpacing = (float)Number(operands, 0);
                break;
            case ContentOperatorKind.SetWordSpacing:
                if (operands.Count >= 1)
                    _textState.WordSpacing = (float)Number(operands, 0);
                break;
            case ContentOperatorKind.SetHorizontalTextScale:
                if (operands.Count >= 1)
                    _textState.HorizontalScale = (float)Number(operands, 0);
                break;
            case ContentOperatorKind.SetTextLeading:
                if (operands.Count >= 1)
                    _textState.TextLeading = (float)Number(operands, 0);
                break;
            case ContentOperatorKind.SetTextRenderMode:
                if (operands.Count >= 1)
                    _textState.RenderMode = (int)Number(operands, 0);
                break;
            case ContentOperatorKind.SetTextRise:
                if (operands.Count >= 1)
                    _textState.TextRise = (float)Number(operands, 0);
                break;
            case ContentOperatorKind.ShowText:
                if (operands.Count >= 1)
                    ShowText(operands[0] as PdfString);
                break;
            case ContentOperatorKind.ShowTextArray:
                ShowTextArray(operands.Count > 0 ? operands[0] as PdfArray : null);
                break;
            case ContentOperatorKind.MoveToNextLineAndShowText:
                TextNewLine();
                if (operands.Count >= 1)
                    ShowText(operands[0] as PdfString);
                break;
            case ContentOperatorKind.SetSpacingMoveAndShowText:
                if (operands.Count >= 1)
                {
                    // aw ac string; a short window reads 0 for what is missing,
                    // from the end, as the walker and mutool do (#2254).
                    _textState.WordSpacing = operands.Count >= 2 ? (float)Number(operands, 0) : 0f;
                    _textState.CharSpacing = operands.Count >= 3 ? (float)Number(operands, 1) : 0f;
                    TextNewLine();
                    ShowText(operands[operands.Count - 1] as PdfString);
                }
                break;
        }
    }

    private void ExecuteResourceOperator(ContentOperatorKind kind, IReadOnlyList<PdfObject> operands)
    {
        switch (kind)
        {
            case ContentOperatorKind.ApplyExtendedGraphicsState:
                if (operands.Count >= 1)
                    ApplyExtGState(Name(operands, 0));
                break;
            case ContentOperatorKind.PaintShading:
                if (operands.Count >= 1)
                    RenderShading(Name(operands, 0));
                break;
        }
    }

    private void ExecuteXObjectImageOperator(ContentOperatorKind kind, ContentOperator op)
    {
        var operands = op.ExecutedOperands;
        switch (kind)
        {
            case ContentOperatorKind.PaintXObject:
                if (operands.Count >= 1)
                    RenderXObject(Name(operands, 0));
                break;
            case ContentOperatorKind.PaintInlineImage:
                if (operands.Count >= 1
                    && operands[0] is PdfDictionary imageParams
                    && op.InlineImageData is { } inlineImageData)
                    RenderInlineImage(imageParams, inlineImageData);
                break;
        }
    }

    private void ExecuteType3Operator(ContentOperatorKind kind, ContentOperator op)
    {
        switch (kind)
        {
            case ContentOperatorKind.SetType3GlyphWidth:
                // d0's wx metric is consumed by PeekType3CharProcWx when /Widths
                // does not cover the code. A stray d0 outside a CharProc is ignored.
                break;
            case ContentOperatorKind.SetType3GlyphWidthAndBounds:
                if (_type3GlyphStack.Count == 0)
                    break;

                _type3GlyphColorLocked = true;
                ApplyType3GlyphBBoxClip(op);
                break;
        }
    }
}
