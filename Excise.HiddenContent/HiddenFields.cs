using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Localization;
using Excise.Objects.Primitives;
using Excise.Xfa;

namespace Excise.HiddenContent;

/// <summary>Finds the form fields and annotations that do not show, each with its reason (#2687).</summary>
internal sealed class HiddenFields(PdfDocument document, HiddenLayers layers)
{
    /// <summary>§12.7.5.3 Table 231: the text is echoed so that it cannot be read.</summary>
    private const int PasswordFlag = 1 << 13;

    private readonly HashSet<PdfDictionary> _boxesOfFields = new(ReferenceEqualityComparer.Instance);

    // ── Fields ────────────────────────────────────────────────────────────

    public IEnumerable<HiddenContentFinding> InForm(CancellationToken cancellationToken)
    {
        var fromXfa = new HashSet<string>(StringComparer.Ordinal);
        foreach (var finding in InXfa(fromXfa, cancellationToken))
            yield return finding;

        foreach (var field in document.GetAcroForm()?.Fields ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var box in field.WidgetDictionaries)
                _boxesOfFields.Add(box);
            // The box Excise makes for an XFA field that is not placed stands on page 1, wherever the field belongs.
            if (fromXfa.Contains(field.FullName))
                continue;
            foreach (var finding in InField(field))
                yield return finding;
        }
    }

    private IEnumerable<HiddenContentFinding> InField(PdfField field)
    {
        var boxes = field.WidgetDictionaries;
        var byReason = new SortedDictionary<HiddenItemReason, (List<HiddenContentPlace> Places, List<PdfDictionary> Boxes, HiddenLayer? Layer)>();
        var sized = false;
        for (var i = 0; i < boxes.Count; i++)
        {
            var area = Area(boxes[i]);
            sized |= area != null;
            var number = field.WidgetPageNumbers[i];
            var page = number is { } n && n >= 1 && n <= document.PageCount ? document.GetPage(n) : null;
            var reason = ReasonFor((PdfAnnotationFlags)boxes[i].ResolveInt(document, "F", 0), boxes[i], area, page, out var layer);
            if (reason == HiddenItemReason.None)
                continue;
            if (!byReason.TryGetValue(reason, out var same))
                byReason[reason] = same = ([], [], layer);
            same.Boxes.Add(boxes[i]);
            if (page != null)
                same.Places.Add(new(page.PageNumber, area));
        }

        var value = ValueOf(field);
        var isPassword = field.FieldType == PdfFieldType.Text && (field.Flags & PasswordFlag) != 0;
        // A box without a size is usual for a signature that is not meant to be seen, and says nothing of itself.
        if (byReason.Count == 0 && !sized && value != null && field.FieldType != PdfFieldType.Signature)
            byReason[HiddenItemReason.NoBox] = ([], [field.RawDictionary], null);

        foreach (var (reason, (places, hidden, layer)) in byReason)
        {
            var some = places.Count > 0 && places.Count < boxes.Count ? (" " + MessageText.Format(Messages.OfItsBoxes, places.Count, boxes.Count)) : "";
            yield return new(HiddenContentKind.HiddenField, Explain(reason, layer) + some)
            {
                Name = field.FullName,
                Text = isPassword ? null : value,
                IsValueWithheld = isPassword && value != null,
                Places = [.. places.OrderBy(p => p.PageNumber)],
                Reason = reason,
                IsForPaper = reason == HiddenItemReason.PrintOnly || layer?.Prints == true,
                Objects = hidden,
            };
        }
    }

    private static string? ValueOf(PdfField field)
    {
        var value = field.FieldType switch
        {
            PdfFieldType.Text => field.DisplayText,
            PdfFieldType.Choice => field.OptionShowing(field.Value),
            PdfFieldType.Button when field.IsPushButton || field.Value == "Off" => null,
            PdfFieldType.Signature => null,
            _ => field.Value,
        };
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    // ── XFA ───────────────────────────────────────────────────────────────

    /// <summary>The fields a dynamic form's layout drew on no page. <paramref name="names"/> gets each one's name.</summary>
    private IEnumerable<HiddenContentFinding> InXfa(HashSet<string> names, CancellationToken cancellationToken)
    {
        if (document.XfaFillSession is not { } session)
            yield break;

        var around = PresenceAround(session.Form);
        var drawn = session.Fields.Where(f => f.PageIndex >= 0).Select(f => f.Node)
            .ToHashSet<XfaFormNode>(ReferenceEqualityComparer.Instance);
        var seen = new HashSet<XfaFormNode>(ReferenceEqualityComparer.Instance);
        foreach (var field in session.Fields)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (field.PageIndex >= 0)
                continue;
            names.Add(field.SomPath);
            // A group's value is its members'. Header and footer fields are listed once for every page.
            if (field.UiKind == "exclGroup" || drawn.Contains(field.Node) || !seen.Add(field.Node))
                continue;

            var presence = field.Presence == "visible" ? around.GetValueOrDefault(field.Node, "visible") : field.Presence;
            var reason = presence switch
            {
                "hidden" => HiddenItemReason.XfaHidden,
                "invisible" => HiddenItemReason.XfaInvisible,
                "inactive" => HiddenItemReason.XfaInactive,
                _ => HiddenItemReason.XfaNeverPlaced,
            };
            var value = string.IsNullOrWhiteSpace(field.Value) || field.UiKind == "button"
                || (field.UiKind == "checkButton" && field.Value == field.OffValue) ? null : field.Value;
            var isPassword = field.UiKind == "passwordEdit";
            yield return new(HiddenContentKind.HiddenField, Explain(reason, null))
            {
                Name = field.SomPath,
                Text = isPassword ? null : value,
                IsValueWithheld = isPassword && value != null,
                Reason = reason,
                IsInXfa = true,
            };
        }
    }

    /// <summary>For every node, the presence of the nearest section around it that is not visible.</summary>
    private static Dictionary<XfaFormNode, string> PresenceAround(XfaFormNode root)
    {
        var around = new Dictionary<XfaFormNode, string>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(XfaFormNode Node, string Presence)>();
        pending.Push((root, "visible"));
        while (pending.TryPop(out var item))
        {
            around[item.Node] = item.Presence;
            var inner = item.Node.Presence == "visible" ? item.Presence : item.Node.Presence;
            foreach (var child in item.Node.Children)
                pending.Push((child, inner));
        }
        return around;
    }

    // ── Annotations ───────────────────────────────────────────────────────

    /// <summary>The page's hidden annotations, and its hidden boxes no field lists. Call after <see cref="InForm"/>.</summary>
    public IEnumerable<HiddenContentFinding> OnPage(PdfPage page, IReadOnlyList<PdfAnnotation> annotations)
    {
        foreach (var annotation in annotations)
        {
            var raw = annotation.RawDictionary;
            var isBox = annotation.Subtype == PdfAnnotationSubtype.Widget;
            if (annotation.Subtype == PdfAnnotationSubtype.Popup || (isBox && _boxesOfFields.Contains(raw)))
                continue;

            var area = Area(raw);
            var reason = ReasonFor(annotation.Flags, raw, area, page, out var layer);
            // §12.5.3: Invisible is only for kinds of annotation no reader knows.
            if (reason == HiddenItemReason.None && annotation.Subtype == PdfAnnotationSubtype.Unknown
                && annotation.Flags.HasFlag(PdfAnnotationFlags.Invisible))
                reason = HiddenItemReason.Hidden;
            // A link draws nothing where it is either.
            if (reason == HiddenItemReason.None
                || (reason == HiddenItemReason.OutsidePage && annotation.Subtype == PdfAnnotationSubtype.Link))
                continue;

            var text = isBox ? (document.Resolve(raw.GetOptional("V") ?? PdfNull.Instance) as PdfString)?.Value
                : annotation.Subtype == PdfAnnotationSubtype.Link ? annotation.Uri ?? annotation.Contents : annotation.Contents;
            var isPassword = isBox && (raw.ResolveInt(document, "Ff", 0) & PasswordFlag) != 0;
            text = string.IsNullOrWhiteSpace(text) ? null : text;
            yield return new(isBox ? HiddenContentKind.HiddenField : HiddenContentKind.HiddenAnnotation, Explain(reason, layer))
            {
                Name = isBox ? raw.ResolveString(document, "T") : AnnotationNames.Of(annotation.Subtype),
                Text = isPassword ? null : text,
                IsValueWithheld = isPassword && text != null,
                Places = [new(page.PageNumber, area)],
                Reason = reason,
                IsForPaper = reason == HiddenItemReason.PrintOnly || layer?.Prints == true,
                Objects = [raw],
            };
        }
    }

    // ── Shared ────────────────────────────────────────────────────────────

    /// <summary>Its <c>/Rect</c>; null when it has none or one without a size.</summary>
    private PdfRectangle? Area(PdfDictionary annotation)
    {
        if (!annotation.ResolveArray(document, "Rect").TryGetNumbers(document, 4, out var r))
            return null;
        var area = new PdfRectangle(r[0], r[1], r[2], r[3]).Normalize();
        return area.Width > 0 && area.Height > 0 ? area : null;
    }

    private HiddenItemReason ReasonFor(
        PdfAnnotationFlags flags, PdfDictionary annotation, PdfRectangle? area, PdfPage? page, out HiddenLayer? layer)
    {
        layer = null;
        if (flags.HasFlag(PdfAnnotationFlags.Hidden))
            return HiddenItemReason.Hidden;
        if (flags.HasFlag(PdfAnnotationFlags.NoView))
            return flags.HasFlag(PdfAnnotationFlags.Print) ? HiddenItemReason.PrintOnly : HiddenItemReason.NotOnScreen;
        layer = layers.Find(annotation.GetOptional("OC"));
        if (layer != null)
            return HiddenItemReason.LayerOff;
        return area is { } box && page != null && !box.IntersectsWith(page.EffectiveCropBox)
            ? HiddenItemReason.OutsidePage : HiddenItemReason.None;
    }

    private static string Explain(HiddenItemReason reason, HiddenLayer? layer) => reason switch
    {
        HiddenItemReason.Hidden => Messages.HiddenOnScreenAndOnPaper,
        HiddenItemReason.NotOnScreen => Messages.NotShownOnScreen,
        HiddenItemReason.PrintOnly => Messages.NotShownOnScreenOnlyOn,
        HiddenItemReason.LayerOff => MessageText.Format(Messages.InALayerThatIsOff, layer?.Name),
        HiddenItemReason.OutsidePage => Messages.OutsideTheVisiblePage,
        HiddenItemReason.NoBox => Messages.HoldsAValueAndHasNo,
        HiddenItemReason.XfaHidden => Messages.HiddenByTheForm,
        HiddenItemReason.XfaInvisible => Messages.SetToBeInvisibleByThe,
        HiddenItemReason.XfaInactive => Messages.TurnedOffByTheForm,
        HiddenItemReason.XfaNeverPlaced => Messages.TheFormPutsItOnNo,
        _ => "",
    };
}

/// <summary>Plain names for the kinds of annotation.</summary>
internal static class AnnotationNames
{
    public static string Of(PdfAnnotationSubtype subtype) => subtype switch
    {
        PdfAnnotationSubtype.Text => Excise.Core.Localization.Messages.Kind_Note,
        PdfAnnotationSubtype.FreeText => Excise.Core.Localization.Messages.Kind_TextBox,
        PdfAnnotationSubtype.Square => Messages.Kind_Rectangle,
        PdfAnnotationSubtype.Circle => Messages.Kind_Ellipse,
        PdfAnnotationSubtype.PolyLine => Messages.Kind_Polyline,
        PdfAnnotationSubtype.Squiggly => Messages.Kind_WavyUnderline,
        PdfAnnotationSubtype.StrikeOut => Excise.Core.Localization.Messages.Kind_Strikethrough,
        PdfAnnotationSubtype.Ink => Messages.Kind_FreehandDrawing,
        PdfAnnotationSubtype.FileAttachment => Messages.Kind_FileAttachment,
        PdfAnnotationSubtype.Widget => Messages.Kind_FormField,
        PdfAnnotationSubtype.Redact => Messages.Kind_RedactionMark,
        PdfAnnotationSubtype.Line => Messages.Kind_Line,
        PdfAnnotationSubtype.Polygon => Messages.Kind_Polygon,
        PdfAnnotationSubtype.Highlight => Messages.Kind_Highlight,
        PdfAnnotationSubtype.Underline => Messages.Kind_Underline,
        PdfAnnotationSubtype.Stamp => Messages.Kind_Stamp,
        PdfAnnotationSubtype.Link => Messages.Kind_Link,
        PdfAnnotationSubtype.Sound => Messages.Kind_Sound,
        PdfAnnotationSubtype.Watermark => Messages.Kind_Watermark,
        PdfAnnotationSubtype.Screen or PdfAnnotationSubtype.Movie => Messages.Kind_Video,
        PdfAnnotationSubtype.Unknown => Messages.Kind_Annotation,
        _ => subtype.ToString(),
    };

    /// <summary>The name inside a sentence, such as "an ellipse".</summary>
    public static string WithArticle(PdfAnnotationSubtype subtype) => subtype switch
    {
        PdfAnnotationSubtype.Text => Messages.KindWithArticle_Note,
        PdfAnnotationSubtype.FreeText => Messages.KindWithArticle_TextBox,
        PdfAnnotationSubtype.Square => Messages.KindWithArticle_Rectangle,
        PdfAnnotationSubtype.Circle => Messages.KindWithArticle_Ellipse,
        PdfAnnotationSubtype.PolyLine => Messages.KindWithArticle_Polyline,
        PdfAnnotationSubtype.Squiggly => Messages.KindWithArticle_WavyUnderline,
        PdfAnnotationSubtype.StrikeOut => Messages.KindWithArticle_Strikethrough,
        PdfAnnotationSubtype.Ink => Messages.KindWithArticle_FreehandDrawing,
        PdfAnnotationSubtype.FileAttachment => Messages.KindWithArticle_FileAttachment,
        PdfAnnotationSubtype.Widget => Messages.KindWithArticle_FormField,
        PdfAnnotationSubtype.Redact => Messages.KindWithArticle_RedactionMark,
        PdfAnnotationSubtype.Line => Messages.KindWithArticle_Line,
        PdfAnnotationSubtype.Polygon => Messages.KindWithArticle_Polygon,
        PdfAnnotationSubtype.Highlight => Messages.KindWithArticle_Highlight,
        PdfAnnotationSubtype.Underline => Messages.KindWithArticle_Underline,
        PdfAnnotationSubtype.Stamp => Messages.KindWithArticle_Stamp,
        PdfAnnotationSubtype.Link => Messages.KindWithArticle_Link,
        PdfAnnotationSubtype.Sound => Messages.KindWithArticle_Sound,
        PdfAnnotationSubtype.Watermark => Messages.KindWithArticle_Watermark,
        PdfAnnotationSubtype.Screen or PdfAnnotationSubtype.Movie => Messages.KindWithArticle_Video,
        _ => Messages.KindWithArticle_Annotation,
    };
}
