using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Xfa;

namespace Excise.Core.HiddenContent;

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
            var reason = ReasonFor((PdfAnnotationFlags)boxes[i].GetInt("F", 0), boxes[i], area, page, out var layer);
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
            var some = places.Count > 0 && places.Count < boxes.Count ? $" ({places.Count} of its {boxes.Count} boxes.)" : "";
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
            var isPassword = isBox && (raw.GetInt("Ff", 0) & PasswordFlag) != 0;
            text = string.IsNullOrWhiteSpace(text) ? null : text;
            yield return new(isBox ? HiddenContentKind.HiddenField : HiddenContentKind.HiddenAnnotation, Explain(reason, layer))
            {
                Name = isBox ? raw.GetStringOrNull("T") : AnnotationNames.Of(annotation.Subtype),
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
        if (!AppearanceMapping.TryGetNumbers(document, annotation.ResolveArray(document, "Rect"), 4, out var r))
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
        HiddenItemReason.Hidden => "Hidden, on screen and on paper.",
        HiddenItemReason.NotOnScreen => "Not shown on screen.",
        HiddenItemReason.PrintOnly => "Not shown on screen, only on paper.",
        HiddenItemReason.LayerOff => $"In a layer that is off: {layer?.Name}.",
        HiddenItemReason.OutsidePage => "Outside the visible page.",
        HiddenItemReason.NoBox => "Holds a value, and has no box on any page to show it.",
        HiddenItemReason.XfaHidden => "Hidden by the form.",
        HiddenItemReason.XfaInvisible => "Set to be invisible by the form, which leaves its space empty.",
        HiddenItemReason.XfaInactive => "Turned off by the form.",
        HiddenItemReason.XfaNeverPlaced => "The form puts it on no page.",
        _ => "",
    };
}

/// <summary>Plain names for the kinds of annotation.</summary>
internal static class AnnotationNames
{
    public static string Of(PdfAnnotationSubtype subtype) => subtype switch
    {
        PdfAnnotationSubtype.Text => "Note",
        PdfAnnotationSubtype.FreeText => "Text box",
        PdfAnnotationSubtype.Square => "Rectangle",
        PdfAnnotationSubtype.Circle => "Ellipse",
        PdfAnnotationSubtype.PolyLine => "Polyline",
        PdfAnnotationSubtype.Squiggly => "Wavy underline",
        PdfAnnotationSubtype.StrikeOut => "Strikethrough",
        PdfAnnotationSubtype.Ink => "Freehand drawing",
        PdfAnnotationSubtype.FileAttachment => "File attachment",
        PdfAnnotationSubtype.Screen or PdfAnnotationSubtype.Movie => "Video",
        PdfAnnotationSubtype.Widget => "Form field",
        PdfAnnotationSubtype.Redact => "Redaction mark",
        PdfAnnotationSubtype.Unknown => "Annotation",
        _ => subtype.ToString(),
    };

    public static string WithArticle(PdfAnnotationSubtype subtype)
    {
        var name = Of(subtype).ToLowerInvariant();
        return (name[0] is 'a' or 'e' or 'i' or 'o' or 'u' ? "an " : "a ") + name;
    }
}
