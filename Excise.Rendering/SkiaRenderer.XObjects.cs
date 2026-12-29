using System.Diagnostics.CodeAnalysis;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Excise.Rendering.Transparency;
using SkiaSharp;
using static Excise.Rendering.Images.DeviceMapping;

namespace Excise.Rendering;

internal partial class RenderContext
{
    #region XObject Rendering (Do operator)

    /// <summary>Which invocation reached <see cref="TryRenderDeviceCmykFormGroup"/>.</summary>
    private enum DeviceCmykGroupEntry
    {
        /// <summary>A <c>/CS /DeviceCMYK</c> group with no soft mask — the pre-#1395 entry, behaviour unchanged.</summary>
        UnmaskedDeviceCmykGroup,

        /// <summary>A group invoked under a <c>/SMask</c> on a DeviceCMYK page (#1395).</summary>
        SoftMaskedGroup,

        /// <summary>A group invoked with <c>/ca</c> &lt; 1 or a non-Normal <c>/BM</c> and no mask, whose <c>/CS</c> is absent (inherited CMYK) (#1395).</summary>
        PlainGroup,
    }

    private void RenderXObject(string nameOperand)
    {
        // Remove leading / if present
        var name = nameOperand.TrimStart('/');
        var xobj = _resources.XObject(name);
        if (xobj == null)
            return;

        if (xobj is not Excise.Core.Primitives.PdfStream stream)
            return;

        if (stream.GetOptional("OC") is { } ocObject && !IsOptionalContentObjectVisible(ocObject))
            return;

        var subtype = stream.GetNameOrNull("Subtype");
        switch (subtype)
        {
            case "Image":
                RenderImageXObject(stream);
                break;
            case "Form":
                RenderFormXObjectAtInvocation(stream);
                break;
        }
    }

    /// <summary>
    /// A <c>Do</c> met while optional content hides paint under both readings, with
    /// <see cref="RenderOptions.ShowExtendedOptionalContent"/> set (#2088). An image draws
    /// nothing. A form whose own /OC is off is skipped, as at a visible <c>Do</c>. Any other
    /// form is walked in this context, outside the transparency-group machinery: a group
    /// child context starts with an empty per-stream stack (it shares only the unscoped one,
    /// #2267) and would paint the hidden content. What the form reveals by ending the hidden span paints on this canvas
    /// without group compositing.
    /// </summary>
    private void WalkFormXObjectInHiddenContent(string nameOperand)
    {
        if (_resources.XObject(nameOperand.TrimStart('/')) is not Excise.Core.Primitives.PdfStream stream
            || stream.GetNameOrNull("Subtype") != "Form")
            return;
        if (stream.GetOptional("OC") is { } ocObject && !IsOptionalContentObjectVisible(ocObject))
            return;
        RenderFormXObject(stream);
    }

    private void RenderFormXObjectAtInvocation(Excise.Core.Primitives.PdfStream formStream)
    {
        var isTransparencyGroup = IsTransparencyGroupForm(formStream);
        if (!isTransparencyGroup)
        {
            RenderFormXObject(formStream);
            return;
        }

        var invocationState = CaptureInvocation();
        var group = ResolveTransparencyGroup(formStream);
        var isDeviceCmykGroup = SkiaRenderer.IsDeviceCmykTransparencyGroup(group, _page.Document);
        var attemptedUnmaskedCmykGroup = isDeviceCmykGroup && invocationState.SoftMask == null;
        if (attemptedUnmaskedCmykGroup &&
            TryRenderDeviceCmykFormGroup(
                formStream, group, invocationState, DeviceCmykGroupEntry.UnmaskedDeviceCmykGroup))
        {
            return;
        }

        if (_pixels.WritesDirectly && GroupInvocationNeedsCompositing(invocationState))
        {
            // #1395. On a DeviceCMYK page the group's contents composite
            // DIRECTLY into the bitmap and its CMYK copy. A Skia
            // SaveLayer opened for this group's /SMask, /ca or /BM therefore
            // held only whatever did NOT take a direct-write path, the mask or
            // alpha was applied to that, and Restore painted the result over
            // the unmasked object that had already escaped. On Ghent GWG168
            // every cell of the "Actual test objects" row came out wrong that
            // way while every mask bitmap was individually correct.
            //
            // A group whose /CS is DeviceCMYK — or absent, which inherits the
            // CMYK page's space — renders through its own child context and
            // offscreen bitmap, and the mask/alpha/blend are applied during the
            // CMYK composite, so blending inside it stays CMYK-exact (#1395's
            // Option B).
            var inheritsDeviceCmyk = isDeviceCmykGroup || group?.GetOptional("CS") == null;
            var entry = invocationState.SoftMask != null
                ? DeviceCmykGroupEntry.SoftMaskedGroup
                : DeviceCmykGroupEntry.PlainGroup;

            // A NON-isolated group composited with a non-Normal blend mode used
            // to be routed AWAY from the child path here, because §11.4.4's
            // backdrop-REMOVAL step did not exist and blending a result that
            // still carried the backdrop over that same backdrop counted it
            // twice. #1504 implements the removal in
            // PagePixels.CompositeGroup, so this is exactly the case that
            // now MUST take the child path: the contained Skia layer is the one
            // place where the seeded backdrop is provably wrong under a
            // non-Normal invocation blend (see RenderFormGroupThroughSkiaLayer).
            //
            // An unmasked /CS /DeviceCMYK group already had its attempt above;
            // if that failed (no usable /BBox, over the pixel limit) a second
            // attempt would fail the same way, so it goes straight to the
            // contained layer rather than an uncontained one.
            if (inheritsDeviceCmyk &&
                !attemptedUnmaskedCmykGroup &&
                TryRenderDeviceCmykFormGroup(formStream, group, invocationState, entry))
            {
                return;
            }

            // An explicit non-CMYK /CS (the group's own blending space is not
            // CMYK), or a CMYK group the child path could not take: keep the
            // Skia layer, but CONTAIN it — refuse every direct write while it
            // is open so the whole group lands in the layer, then fold the
            // composite back into the CMYK backdrop for the region it covers.
            _pixels.DrawContained(
                GetFormInvocationBounds(formStream),
                () => RenderFormGroupThroughSkiaLayer(formStream, group, invocationState));
            return;
        }

        RenderFormGroupThroughSkiaLayer(formStream, group, invocationState);
    }

    /// <summary>
    /// A group invocation is more than "draw the contents" when it carries a
    /// soft mask, a constant alpha below one, or a non-Normal blend mode — the
    /// three compositing parameters §11.6.6 applies to the finished group.
    /// </summary>
    private static bool GroupInvocationNeedsCompositing(InvocationCompositing invocationState)
        => invocationState.SoftMask != null ||
           invocationState.FillAlpha < 1f ||
           invocationState.BlendMode != SKBlendMode.SrcOver;

    private void RenderFormGroupThroughSkiaLayer(
        Excise.Core.Primitives.PdfStream formStream,
        Excise.Core.Primitives.PdfDictionary? group,
        InvocationCompositing invocationState)
    {
        using var paint = new SKPaint
        {
            BlendMode = invocationState.BlendMode,
            Color = SKColors.White.WithAlpha((byte)Math.Clamp(invocationState.FillAlpha * 255, 0, 255)),
            IsAntialias = _options.AntiAlias
        };

        var layerBounds = GetFormInvocationBounds(formStream);
        if (_canvas.IsCollecting)
        {
            DrawGroupOnPaper(formStream, group, invocationState, layerBounds);
            return;
        }

        void DrawFormContent()
        {
            // The walker's EnterTransparencyGroup starts the contents at Normal, alpha 1
            // and no soft mask (§11.6.6).
            RenderFormXObjectAsGroup(formStream);
        }

        var isolated = IsIsolatedTransparencyGroup(group);
        var knockout = IsKnockoutTransparencyGroup(group);
        var normalInvocation = invocationState.BlendMode == SKBlendMode.SrcOver;
        // #2244: only here does the isolated layer differ from §11.4.4. Gated on
        // the contents so ordinary groups keep the single layer.
        var removeBackdropUnderBlend = !isolated && !knockout && !normalInvocation &&
            FormContentsMayBlend(formStream);

        // #2234, §11.4.4 NOTE 5: a non-isolated, non-knockout group composited
        // with Normal at alpha 1 and no mask is transparent to grouping; its
        // objects composite onto the backdrop exactly as if ungrouped. So no
        // layer: the objects draw onto whatever the canvas holds now (the page,
        // or the enclosing group's layer), and a /BM inside acts on it. This is
        // the common shape (an annotation appearance invoking its /Group form,
        // Illustrator's grouped objects) and also the cheapest.
        if (!isolated && !knockout && normalInvocation &&
            invocationState.SoftMask == null && invocationState.FillAlpha >= 1f)
        {
            DrawFormContent();
            return;
        }

        if (invocationState.SoftMask != null)
        {
            // #2255: the #2226 bitmap, composited plainly into the masked layer;
            // the mask, /ca and /BM stay on that layer. Isolated groups only: the
            // child bitmap starts empty, the isolated result.
            Action drawGroup = DrawFormContent;
            if (isolated &&
                FormMayPaintOverprintedProcessColorantImage(formStream, group) &&
                TryGetLayerBounds(layerBounds, out var overprintBounds))
            {
                drawGroup = () =>
                {
                    using var plainPaint = new SKPaint { IsAntialias = _options.AntiAlias };
                    if (!TryRenderOverprintGroupIntoChildBitmap(formStream, invocationState, overprintBounds, plainPaint))
                        DrawFormContent();
                };
            }

            RenderWithCurrentSoftMask(
                drawGroup,
                paint,
                layerBounds,
                // Seed only under a Normal invocation: under any other /BM,
                // Restore would blend a layer that already holds the
                // backdrop against that same backdrop (see
                // RenderWithCurrentSoftMask). The isolated layer is exact
                // there whenever the group's own contents are Normal.
                seedBackdrop: !isolated && normalInvocation,
                // DrawFormContent draws the group at full alpha; the
                // group's own /ca belongs to the composite of the finished
                // group (§11.6.6), so it goes on the layer. Every other
                // caller has its alpha in the content already (#1393).
                layerAlpha: invocationState.FillAlpha,
                removeBackdropUnderBlend: removeBackdropUnderBlend);
            return;
        }

        if (!TryGetLayerBounds(layerBounds, out var bounds))
        {
            DrawFormContent();
            return;
        }

        // #2234: a non-isolated, non-knockout group under a Normal invocation
        // with /ca < 1 (no mask). §11.4.4 composites the group's objects onto
        // its backdrop (a0, C0), giving (an, Cn), then removes the backdrop and
        // composites the result at ca. Worked through in premultiplied form,
        // with any blend modes inside the group and ANY backdrop alpha a0, that
        // whole sequence reduces to a linear interpolation:
        //
        //     result = (1 - ca) * a0*C0 + ca * an*Cn
        //
        // so a layer initialised with the backdrop (the PARENT layer's pixels,
        // which is the group's backdrop even when nested, unlike a copy of the
        // root page) and restored through an arithmetic lerp is exact. The
        // removal step that a single-alpha Skia layer cannot express is never
        // needed. NonIsolatedGroupCompositingTests pins it with partial alpha
        // inside the group over a non-empty backdrop.
        //
        // Still ISOLATED here, with reasons:
        // - /I true: correct by definition.
        // - /K true: the RGB path implements no knockout at all; such a group
        //   keeps the plain isolated layer it always had (#2244, open).
        // - a non-Normal invocation /BM: exact whenever the group's contents
        //   are Normal; when they may blend, TryRenderNonIsolatedGroupUnderBlend
        //   below removes the backdrop instead (#2244).
        if (!isolated && !knockout && normalInvocation)
        {
            using var lerp = SKBlender.CreateArithmetic(
                0f, invocationState.FillAlpha, 1f - invocationState.FillAlpha, 0f, true);
            using var lerpPaint = new SKPaint { Blender = lerp, IsAntialias = _options.AntiAlias };
            var layerSaveCount = SaveGroupLayer(bounds, lerpPaint, initializeWithBackdrop: true);
            try
            {
                DrawFormContent();
            }
            finally
            {
                _canvas.RestoreToCount(layerSaveCount);
            }
            return;
        }

        if (removeBackdropUnderBlend &&
            TryRenderNonIsolatedGroupUnderBlend(DrawFormContent, bounds, paint, drawMask: null))
        {
            return;
        }

        // #2226: same isolated result, in a bitmap an overprinting image can read.
        if (FormMayPaintOverprintedProcessColorantImage(formStream, group) &&
            TryRenderOverprintGroupIntoChildBitmap(formStream, invocationState, bounds, paint))
        {
            return;
        }

        _canvas.SaveLayer(bounds, paint);
        try
        {
            DrawFormContent();
        }
        finally
        {
            _canvas.Restore();
        }
    }

    /// <summary>
    /// True when a non-Normal blend mode may be set while <paramref name="formStream"/>
    /// runs: an <c>/ExtGState</c> with a <c>/BM</c> other than Normal or
    /// Compatible in its resources, or in those of a form XObject or tiling
    /// pattern it can reach. Only a cost gate for #2244: the backdrop-removal
    /// composite is exact for Normal contents too, so a form without its own
    /// <c>/Resources</c> (which inherits the caller's) answers true.
    /// </summary>
    private bool FormContentsMayBlend(Excise.Core.Primitives.PdfStream formStream)
    {
        var visited = new HashSet<Excise.Core.Primitives.PdfObject>(ReferenceEqualityComparer.Instance);
        return StreamResourcesMayBlend(formStream, visited, depth: 0, inheritsIfMissing: true);
    }

    private bool StreamResourcesMayBlend(
        Excise.Core.Primitives.PdfStream stream,
        HashSet<Excise.Core.Primitives.PdfObject> visited,
        int depth,
        bool inheritsIfMissing)
    {
        if (depth > 16 || !visited.Add(stream))
            return false;

        if (ResolveOrNull(stream.GetOptional("Resources")) is not Excise.Core.Primitives.PdfDictionary resources)
            return inheritsIfMissing;

        if (ResolveOrNull(resources.GetOptional("ExtGState")) is Excise.Core.Primitives.PdfDictionary extGStates)
        {
            foreach (var key in extGStates.Keys.Select(k => k.Value))
            {
                if (ResolveOrNull(extGStates.GetOptional(key)) is Excise.Core.Primitives.PdfDictionary gs &&
                    BlendEntryIsNonNormal(ResolveOrNull(gs.GetOptional("BM"))))
                {
                    return true;
                }
            }
        }

        foreach (var category in new[] { "XObject", "Pattern" })
        {
            if (ResolveOrNull(resources.GetOptional(category)) is not Excise.Core.Primitives.PdfDictionary entries)
                continue;
            foreach (var key in entries.Keys.Select(k => k.Value))
            {
                if (ResolveOrNull(entries.GetOptional(key)) is Excise.Core.Primitives.PdfStream child &&
                    (category == "Pattern" ||
                     string.Equals(child.GetNameOrNull("Subtype"), "Form", StringComparison.Ordinal)) &&
                    StreamResourcesMayBlend(child, visited, depth + 1, inheritsIfMissing: category == "XObject"))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private Excise.Core.Primitives.PdfObject? ResolveOrNull(Excise.Core.Primitives.PdfObject? value)
        => value == null ? null : _page.Document.Resolve(value);

    private static bool BlendEntryIsNonNormal(Excise.Core.Primitives.PdfObject? blend) => blend switch
    {
        Excise.Core.Primitives.PdfName name => name.Value is not ("Normal" or "Compatible"),
        Excise.Core.Primitives.PdfArray array => array.Any(e => e is Excise.Core.Primitives.PdfName n && n.Value is not ("Normal" or "Compatible")),
        _ => false,
    };

    /// <summary>
    /// §11.6.6 Table 145 <c>/I</c>: a group is isolated only when it says
    /// <c>/I true</c>. The default is FALSE, and CLAUDE.md rule 7 applies: an
    /// absent <c>/I</c> is a non-isolated group (#2234, pinned by a fixture
    /// that omits it). The one reading of <c>/I</c> for page content,
    /// annotation appearances and the DeviceCMYK child path.
    /// </summary>
    private bool IsIsolatedTransparencyGroup(Excise.Core.Primitives.PdfDictionary? group)
        => ResolveGroupBool(group, "I");

    /// <summary>§11.6.6 Table 145 <c>/K</c>: knockout only when <c>/K true</c>; default false.</summary>
    private bool IsKnockoutTransparencyGroup(Excise.Core.Primitives.PdfDictionary? group)
        => ResolveGroupBool(group, "K");

    private bool ResolveGroupBool(Excise.Core.Primitives.PdfDictionary? group, string key)
    {
        var value = group?.GetOptional(key);
        if (value == null)
            return false;
        return (_page.Document.Resolve(value) ?? value) is Excise.Core.Primitives.PdfBoolean { Value: true };
    }

    private bool IsTransparencyGroupForm(Excise.Core.Primitives.PdfStream formStream)
    {
        var group = ResolveTransparencyGroup(formStream);
        return string.Equals(group?.GetNameOrNull("S"), "Transparency", StringComparison.Ordinal);
    }

    private Excise.Core.Primitives.PdfDictionary? ResolveTransparencyGroup(Excise.Core.Primitives.PdfStream formStream)
    {
        var groupObj = formStream.GetOptional("Group");
        return groupObj != null
            ? _page.Document.Resolve(groupObj) as Excise.Core.Primitives.PdfDictionary
            : null;
    }

    private SKRect? GetFormInvocationBounds(Excise.Core.Primitives.PdfStream formStream)
    {
        var bbox = ResolveArray(formStream, "BBox");
        if (bbox == null || bbox.Count < 4)
            return null;

        var bounds = new SKRect(
            (float)Math.Min(ArrayNumberOrDefault(bbox, 0), ArrayNumberOrDefault(bbox, 2)),
            (float)Math.Min(ArrayNumberOrDefault(bbox, 1), ArrayNumberOrDefault(bbox, 3)),
            (float)Math.Max(ArrayNumberOrDefault(bbox, 0), ArrayNumberOrDefault(bbox, 2)),
            (float)Math.Max(ArrayNumberOrDefault(bbox, 1), ArrayNumberOrDefault(bbox, 3)));
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return null;

        var matrix = GetMatrix(ResolveArray(formStream, "Matrix"));
        return MapRect(matrix, bounds);
    }

    /// <summary>
    /// Category-based, cache-reusing check for "this form's content stream
    /// cannot mark the page at all" (#1426). Uses the same
    /// <see cref="Excise.Core.Content.OperatorCategory"/> the parser already
    /// assigns every operator, rather than a second hand-rolled operator
    /// list -- PathPainting/TextShowing/Shading/XObject are exactly the
    /// categories that can put ink on the page; every other category
    /// (graphics/text state, path construction, clipping, colour, marked
    /// content, compatibility) cannot by construction. Reuses the same
    /// byte[]-keyed parse cache <see cref="ParseContent"/> already
    /// relies on, so a form invoked dozens of times (the exact shape this
    /// exists for) only pays the parse cost once.
    /// </summary>
    private bool FormContentStreamPaintsNothing(Excise.Core.Primitives.PdfStream formStream)
    {
        var contentBytes = formStream.DecodedDataOrEmpty;
        if (contentBytes.Length == 0)
            return true;

        if (!_resourceScope.TryGetParsedContent(contentBytes, out var content))
        {
            content = new Excise.Core.Content.ContentStreamParser(contentBytes, _page)
            { ComputeOperatorMetadata = false }
                .Parse(_cancellationToken);
            _resourceScope.CacheParsedContent(contentBytes, content);
        }

        foreach (var op in content!.Operators)
        {
            switch (op.Category)
            {
                case Excise.Core.Content.OperatorCategory.PathPainting:
                case Excise.Core.Content.OperatorCategory.TextShowing:
                case Excise.Core.Content.OperatorCategory.Shading:
                case Excise.Core.Content.OperatorCategory.XObject:
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Render a transparency group on a DeviceCMYK page through a child
    /// context with its own offscreen bitmap and CMYK copy, then
    /// composite the finished group onto this context's.
    ///
    /// <para><b>Containment (#1395).</b> Every DeviceCMYK direct-write path the
    /// group's contents take — blend/overprint fills, image backdrop
    /// composites, nested CMYK groups — writes into the CHILD's
    /// <see cref="PagePixels"/>, never into this context's. The group's compositing parameters
    /// then act on the whole finished group during
    /// <see cref="PagePixels.CompositeGroup"/>: the soft mask as a
    /// per-pixel factor on the group alpha, <c>/ca</c> as a constant factor,
    /// <c>/BM</c> as the CMYK blend against this context's backdrop.</para>
    ///
    /// <para>Every entry starts the child at Normal / alpha 1 / no mask
    /// (§11.6.6). The two #1395 entries (<see cref="DeviceCmykGroupEntry.SoftMaskedGroup"/>,
    /// <see cref="DeviceCmykGroupEntry.PlainGroup"/>) additionally clip the
    /// group region to the device clip.</para>
    /// </summary>
    private bool TryRenderDeviceCmykFormGroup(
        Excise.Core.Primitives.PdfStream formStream,
        Excise.Core.Primitives.PdfDictionary? group,
        InvocationCompositing invocationState,
        DeviceCmykGroupEntry entry)
    {
        // Inside a contained Skia layer nothing may bypass the layer,
        // including a nested CMYK group (#1395).
        if (group == null || !_pixels.WritesDirectly)
            return false;

        // #1426: a degenerate/no-op form still gets a full group-bitmap
        // allocate + backdrop-sync + composite on every invocation without
        // this check -- measured at 57 invocations on the mesh-shading
        // Class B fixture, ~1.7 GB of memory traffic per render to paint
        // nothing. Per ISO 32000-1 §11.4/§11.6.6 a group that paints
        // nothing contributes nothing to the backdrop either way, so
        // skipping straight past both the group-bitmap path AND the
        // sync of the CMYK copy is correct, not
        // just fast -- verified against mutool/pdftocairo on both known
        // fixtures, see RenderTailEmptyTransparencyGroupTests.
        if (FormContentStreamPaintsNothing(formStream))
            return true;

        var invocationBounds = GetFormInvocationBounds(formStream);
        if (invocationBounds == null)
            return false;

        var parentMatrix = _canvas.TotalMatrix;
        var region = _pixels.PixelsAround(parentMatrix.MapRect(invocationBounds.Value));
        var isContained = entry != DeviceCmykGroupEntry.UnmaskedDeviceCmykGroup;
        if (isContained)
        {
            // The child canvas does not inherit this canvas's clip and the
            // composite writes pixels directly, so without this a group drawn
            // inside `re W n` would composite outside it. The device clip
            // bounds are the clip's bounding box: exact for the rectangular
            // clips producers wrap groups in, conservative for path clips.
            region = _pixels.WithinClip(region);
        }

        if (PagePixels.HasNoPixels(region))
            return true;
        if ((long)region.Width * region.Height > _options.MaxPixelCount)
            return false;

        // #2250: the group seeds from, and composites onto, this backdrop.
        _pixels.SyncPageCmykBeforeRead(region);

        byte[]? maskPlane = null;
        if (entry == DeviceCmykGroupEntry.SoftMaskedGroup &&
            !TryRasterizeDeviceCmykGroupSoftMask(
                invocationState, parentMatrix, region.Left, region.Top, region.Width, region.Height, out maskPlane))
        {
            // The caller falls back to the contained Skia layer, whose
            // RenderWithCurrentSoftMask handles every mask shape this cannot.
            return false;
        }

        var isIsolated = IsIsolatedTransparencyGroup(group);

        // A non-isolated group composited with a non-Normal invocation /BM
        // needs THIS context's CMYK copy to agree with what is
        // actually in THIS context's bitmap before the seed is taken: the
        // blend runs against the seeded backdrop, so RGB paint that landed
        // in the bitmap without reaching the copy has to be folded
        // in first. In a child group's bitmap that must leave unpainted pixels
        // alone, or it destroys the seed precisely over the
        // region the nested group's blend is about to act on, and the nested group's raw
        // colour lands on the page at full strength (pdf.js issue13520, #1505).
        if (!isIsolated && invocationState.BlendMode != SKBlendMode.SrcOver)
            _pixels.SyncCmyk(region);

        using var groupBitmap = new SKBitmap(region.Width, region.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var groupCanvas = new SKCanvas(groupBitmap);
        groupCanvas.Clear(SKColors.Transparent);
        var groupMatrix = parentMatrix;
        groupMatrix.TransX -= region.Left;
        groupMatrix.TransY -= region.Top;
        groupCanvas.SetMatrix(groupMatrix);

        using var child = new RenderContext(
            groupCanvas,
            _page,
            _options,
            _resourceScope,
            _cancellationToken,
            groupBitmap,
            startsInDeviceCmykTransparencyGroup: true,
            // groupBitmap was just Clear(Transparent)'d, under EVERY entry
            // — which is what #1510 is about.
            rootBitmapIsTransparencyGroupBitmap: true)
        {
            PageInDevice = PageSeenFrom(region.Left, region.Top),
        };
        child._resourcesStack.Push(_page.Resources);
        child._pixels.BeginGroup(_pixels, region, isIsolated, IsKnockoutTransparencyGroup(group), isContained);
        try
        {
            // §11.6.6: a group's content starts at blend mode Normal, alpha
            // constants 1.0 and no soft mask; the invocation's /ca, /BM and
            // /SMask apply once, to the finished group, in the composite below.
            // The Skia layer path does the same reset in DrawFormContent. Until
            // #1395 this entry kept the invocation's /ca inside the group AND
            // applied it on the composite (~0.125 where the spec says 0.5 for a
            // /ca 0.5 group over a wash) — no Ghent gwg160–162 group is invoked
            // with /ca below 1, so no contract saw it. See
            // DeviceCmykSoftMaskedGroupTests' constant-alpha rows.
            RenderFormInGroupChild(child, formStream);

            // Text, shadings, DeviceGray/RGB fills, and any fill carrying its OWN
            // /SMask (TryPaintDeviceCmykBlendPath refuses those) are painted
            // by Skia into groupBitmap without touching the child's CMYK
            // copy. The composite reads COLOUR from the copy, so without this
            // those pixels would composite as whatever it held.
            // GWG168's masked groups contain exactly such nested masked
            // fills; GWG1610/1611's contain text.
            //
            // Under EVERY entry, the explicit /CS /DeviceCMYK one included: until #2201 that
            // one synced only after a shading or tiling pattern, so on a page whose own group
            // is DeviceCMYK, the titles, labels and footers of every placed Ghent V50 patch
            // vanished.
            child._pixels.SyncCmyk();
        }
        finally
        {
            child._resourcesStack.Clear();
        }

        // #1514: /ca applies inside a knockout parent too. Nothing in §11.4.6 makes a
        // knockout group ignore its members' constant alpha; what knockout changes is the
        // BACKDROP each element composites against, which CompositeGroup handles. Ignoring it
        // painted Ghent GWG161's "Opacity (0%)" cell at full strength and drew the very X the
        // page exists to forbid ("If an 'X' appears, rendering of Knockout Transparency Groups
        // is not performed correctly").
        _pixels.CompositeGroup(
            child._pixels,
            region.Location,
            invocationState.BlendMode,
            invocationState.FillAlpha,
            maskPlane);
        return true;
    }

    /// <summary>
    /// Rasterise the invocation's <c>/SMask</c> into a device-space mask plane
    /// aligned with a DeviceCMYK group bitmap at (<paramref name="left"/>,
    /// <paramref name="top"/>): one byte per pixel, 0 = fully masked out,
    /// 255 = fully revealed (#1395).
    ///
    /// <para>The mask is produced the way <see cref="RenderWithCurrentSoftMask"/>
    /// produces it — the same <c>/G</c> rendering (§11.6.5.2 independence from
    /// the caller, <c>/BC</c> backdrop), the same luminosity colour filter and
    /// the same <c>/TR</c> table — so a mask means the same thing on a CMYK page
    /// as on an RGB one. Two differences, both spec-driven:</para>
    /// <list type="bullet">
    /// <item>It is rendered directly in DEVICE space for exactly this region,
    /// rather than into a user-space rectangle scaled to a bitmap, so it stays
    /// aligned under rotated or skewed CTMs.</item>
    /// <item>It uses the CTM in force when the <c>gs</c> that set the mask ran
    /// (§11.6.5.1), when that <c>gs</c> ran in this context. A mask inherited
    /// from another context falls back to the CTM at invocation.</item>
    /// </list>
    /// <para><c>/S /Alpha</c> takes the group's alpha (composited over a
    /// transparent backdrop, <c>/BC</c> ignored) instead of its luminosity.</para>
    ///
    /// <para>Returns true with a null plane when the mask is <c>/S /None</c>
    /// (no mask applies). Returns false when the mask cannot be produced here —
    /// no usable <c>/G</c> form, or a legacy non-dictionary mask — so the
    /// caller falls back to the contained Skia layer and its established
    /// handling of those shapes.</para>
    /// </summary>
    private bool TryRasterizeDeviceCmykGroupSoftMask(
        InvocationCompositing invocationState,
        SKMatrix invocationMatrix,
        int left,
        int top,
        int width,
        int height,
        out byte[]? maskPlane)
    {
        maskPlane = null;
        if (invocationState.SoftMask == null)
            return true;

        var resolution = ResolveSoftMask(
            invocationState.SoftMask,
            out _,
            out var maskStream,
            out var maskDictionary);
        if (resolution == SoftMaskResolution.Disabled)
            return true;

        if (resolution != SoftMaskResolution.Usable ||
            maskStream == null ||
            maskDictionary == null ||
            !string.Equals(maskStream.GetNameOrNull("Subtype"), "Form", StringComparison.Ordinal))
        {
            return false;
        }

        var isAlphaMask = string.Equals(maskDictionary.GetNameOrNull("S"), "Alpha", StringComparison.Ordinal);

        var maskMatrix = invocationState.SoftMaskSpace is { } gsTime
            ? gsTime.DeviceMatrix
            : invocationMatrix;
        maskMatrix.TransX -= left;
        maskMatrix.TransY -= top;

        using var maskBitmap = RenderFormSoftMaskIntoBitmap(
            maskStream,
            width,
            height,
            maskMatrix,
            maskDictionary,
            alphaSubtype: isAlphaMask);
        if (maskBitmap == null)
            return false;

        // #2357: the same 8-bit plane the Skia layer path composites (luminosity or alpha, then /TR).
        using var planeBitmap = CreateSoftMaskAlphaPlane(
            maskBitmap, luminosity: !isAlphaMask, CreateSoftMaskTransferTable(maskDictionary));
        var planePixels = planeBitmap.GetPixelSpan();
        var planeRowBytes = planeBitmap.RowBytes;
        var plane = new byte[checked(width * height)];
        for (var y = 0; y < height; y++)
            planePixels.Slice(y * planeRowBytes, width).CopyTo(plane.AsSpan(y * width, width));

        maskPlane = plane;
        return true;
    }

    private void RenderFormXObject(Excise.Core.Primitives.PdfStream formStream)
    {
        // Cycle detection: a Form XObject that ends up invoking itself
        // (transitively) would otherwise recurse until the .NET stack
        // overflows, which is uncatchable and aborts the whole process.
        if (!_resourceScope.ActiveContent.Add(formStream)) return;
        if (_formXObjectDepth >= MaxFormXObjectDepth)
        {
            _resourceScope.ActiveContent.Remove(formStream);
            return;
        }
        _formXObjectDepth++;

        try
        {
            RenderFormXObjectInner(formStream);
        }
        finally
        {
            _resourceScope.ActiveContent.Remove(formStream);
            _formXObjectDepth--;
        }
    }

    private void RenderFormXObjectInner(Excise.Core.Primitives.PdfStream formStream)
    {
        // Form XObjects contain their own content stream
        // Get the form's content and render it recursively
        var formContent = formStream.DecodedDataOrEmpty;
        if (formContent.Length == 0)
            return;

        var savedCanvasCount = _canvas.SaveCount;
        var savedStateStack = SnapshotGraphicsStateStack();
        var savedStackFloor = EnterNestedStateStackFloor();
        var savedState = _state.Clone();
        var savedTextState = _textState.Clone();
        // §8.10.1: a form XObject's execution is bracketed by an implicit
        // q/Q, so the font it selects must not survive the `Do` — and the
        // RESOLVED font is the font, not the name (#986). This site saved the
        // name and size and not the resolved font, which is the incoherent
        // middle: after a form set `/F2 24 Tf`, the page's next unstyled run
        // reported F1@24 while drawing out of F2's typeface, widths and
        // encoding. MEASURED at 72 dpi on a Helvetica page whose form selects
        // Courier: excise drew the post-`Do` `(MMMM)` run 58 px wide where
        // mutool, pdftocairo and Ghostscript all draw it 78 px wide.
        var savedFont = _currentFont;
        var savedInTextBlock = _inTextBlock;
        var savedCurrentPath = _currentPath;
        var savedPendingClipEvenOdd = _pendingClipEvenOdd;
        var savedPendingTextClipPath = _pendingTextClipPath;
        var savedMarkedContentFloor = _markedContentFloor;
        _markedContentFloor = _optionalContentVisibilityStack.Count;

        _currentPath = null;
        _pendingClipEvenOdd = null;
        _pendingTextClipPath = null;
        _canvas.Save();

        // Push the form's own /Resources so font / XObject lookups inside
        // its content stream resolve against the form's resource dict
        // first (with fallback to outer scopes via the resources stack).
        // PDF 32000-2 §7.8.3: a Form XObject inherits resources from its
        // page, so falling through is required for forms that omit names
        // their content references.
        var formResources = formStream.GetOptional("Resources") is { } resObj
            ? _page.Document.Resolve(resObj) as Excise.Core.Primitives.PdfDictionary
            : null;
        _resourcesStack.Push(formResources);

        try
        {
            // Apply the form's transformation matrix if present
            var matrixArray = ResolveArray(formStream, "Matrix");
            if (matrixArray != null && matrixArray.Count >= 6)
            {
                var matrix = GetMatrix(matrixArray);
                _canvas.Concat(in matrix);
            }

            // §8.10.2: /BBox clips the form. A /BBox that bounds no area (too
            // few entries, zero width or height) clips everything away, as
            // mutool, pdftocairo and Ghostscript do (#2419).
            var bboxArray = ResolveArray(formStream, "BBox");
            if (bboxArray != null)
            {
                if (bboxArray.Count < 4)
                    return;
                var x0 = (float)ArrayNumberOrDefault(bboxArray, 0);
                var y0 = (float)ArrayNumberOrDefault(bboxArray, 1);
                var x1 = (float)ArrayNumberOrDefault(bboxArray, 2);
                var y1 = (float)ArrayNumberOrDefault(bboxArray, 3);
                var bounds = new SKRect(
                    Math.Min(x0, x1),
                    Math.Min(y0, y1),
                    Math.Max(x0, x1),
                    Math.Max(y0, y1));
                if (bounds.Width <= 0 || bounds.Height <= 0)
                    return;
                _canvas.ClipRect(bounds, SKClipOperation.Intersect, _options.AntiAlias);
            }

            // Parse and render the form's content stream through the same
            // typed operator path as normal page content. Resource resolution
            // stays on the renderer's stack, so local form resources still
            // override inherited page resources during execution. Inside page
            // content the walker brackets the form as §8.10.1 says and owns its
            // text layout (#2386 step 5), as it does for the page.
            double[]? formMatrix = matrixArray is { Count: >= 6 }
                ? [.. Enumerable.Range(0, 6).Select(i => ArrayNumberOrDefault(matrixArray, i, i is 0 or 3 ? 1 : 0))]
                : null;
            var entry = _walkedFormEntry;
            _walkedFormEntry = WalkedFormEntry.Form;
            ExecuteWalkedNested(formContent, walker => entry switch
            {
                WalkedFormEntry.TransparencyGroup => walker.EnterTransparencyGroup(formResources, formMatrix),
                WalkedFormEntry.SoftMaskGroup => walker.EnterSoftMaskGroup(formResources, formMatrix),
                _ => walker.EnterNested(formResources, formMatrix, fromIdentityCtm: false),
            });
        }
        finally
        {
            UnwindMarkedContentTo(_markedContentFloor);
            _markedContentFloor = savedMarkedContentFloor;
            _currentPath?.Dispose();
            _pendingTextClipPath?.Dispose();
            RestoreGraphicsStateStack(savedStateStack);
            _stateStackFloor = savedStackFloor;
            _state = savedState;
            _textState = savedTextState;
            _currentFont = savedFont;
            _inTextBlock = savedInTextBlock;
            _currentPath = savedCurrentPath;
            _pendingClipEvenOdd = savedPendingClipEvenOdd;
            _pendingTextClipPath = savedPendingTextClipPath;
            _resourcesStack.Pop();
            _canvas.RestoreToCount(savedCanvasCount);
        }
    }

    private GraphicsState[] SnapshotGraphicsStateStack()
    {
        var snapshot = _stateStack.ToArray();
        for (var i = 0; i < snapshot.Length; i++)
            snapshot[i] = snapshot[i].Clone();
        return snapshot;
    }

    private void RestoreGraphicsStateStack(GraphicsState[] snapshot)
    {
        _stateStack.Clear();
        for (var i = snapshot.Length - 1; i >= 0; i--)
            _stateStack.Push(snapshot[i]);
    }

    #endregion
}
