using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Copying a placed annotation out of a document and into the same or another one (#2643). What is
/// copied is a one-page PDF of its own: the annotation, on a page cut to its size.
/// </summary>
internal static class PdfAnnotationTransfer
{
    /// <summary>
    /// What a copy keeps (ISO 32000-2 §12.5.2 and §12.5.6). A list of what to keep, not of what to
    /// drop, because the rest may name pages, actions, layers or form fields of the document it came from.
    /// </summary>
    internal static readonly string[] Kept =
    [
        "Type", "Subtype", "Rect", "Contents", "F", "C", "CA", "ca", "BM", "Border", "BS", "BE", "AS", "Lang",
        "T", "Subj", "CreationDate", "RC", "Name", "DA", "DS", "Q", "IT", "CL", "RD",
        "L", "LE", "LL", "LLE", "LLO", "IC", "Cap", "CP", "CO", "Vertices", "InkList", "Path", "Sy",
        "State", "StateModel", "RT",
    ];

    /// <summary>Entries of an appearance that belong to the document it came from.</summary>
    internal static readonly string[] AppearanceTies = ["OC", "StructParent", "StructParents", "PieceInfo", "LastModified", "Metadata"];

    internal const PdfAnnotationFlags Cleared =
        PdfAnnotationFlags.Locked | PdfAnnotationFlags.LockedContents | PdfAnnotationFlags.ReadOnly
        | PdfAnnotationFlags.Hidden | PdfAnnotationFlags.Invisible | PdfAnnotationFlags.NoView;

    /// <summary>
    /// Whether the annotation is an object of its own on the page: a note, a stamp or picture, a text box
    /// or a drawing. Text markup belongs to its words, and a certificate signature is a form field.
    /// </summary>
    internal static bool CanCopy(PdfAnnotation annotation) =>
        annotation.Subtype == PdfAnnotationSubtype.Text ? !annotation.IsReply : CanMove(annotation);

    /// <summary>As <see cref="CanCopy"/>, without the notes, which move with their card.</summary>
    internal static bool CanMove(PdfAnnotation annotation) => annotation.Subtype
        is PdfAnnotationSubtype.Stamp or PdfAnnotationSubtype.FreeText or PdfAnnotationSubtype.Line
        or PdfAnnotationSubtype.Square or PdfAnnotationSubtype.Circle or PdfAnnotationSubtype.Polygon
        or PdfAnnotationSubtype.PolyLine or PdfAnnotationSubtype.Ink;

    /// <summary>Copy an annotation, with the replies to it when it is about to be cut.</summary>
    internal static byte[] Copy(PdfDocument document, int pageNumber, PdfAnnotation annotation, bool withReplies)
    {
        if (!CanCopy(annotation))
            throw new ArgumentException("This kind of annotation cannot be copied.", nameof(annotation));

        var page = document.GetPage(pageNumber);
        var box = AnnotationGeometry.Read(document, annotation).Rect;
        using var copy = PdfDocument.CreateNew();
        var target = copy.Pages.AddBlank();
        // At least a point each way: a level line may have a flat /Rect, and a page may not.
        target.Dictionary["MediaBox"] = PdfArray.FromRectangle(
            box.Left, box.Bottom, Math.Max(box.Right, box.Left + 1), Math.Max(box.Top, box.Bottom + 1));
        target.Dictionary.SetInt("Rotate", page.Rotation);
        AddThread(copy, 1, document, annotation, withReplies ? Replies(document, page, annotation) : [], AnnotationGeometry.Read(document, annotation));
        return copy.SaveToBytes();
    }

    /// <summary>
    /// Put a copy on a page and return the annotation added; null when <paramref name="copied"/> holds none.
    /// It comes back at the place it was copied from, or one step lower right for each copy already there.
    /// </summary>
    /// <param name="at">Where to put it instead: its middle, or a note's upper left corner.</param>
    internal static PdfAnnotation? Paste(PdfDocument document, int pageNumber, byte[] copied, (double X, double Y)? at = null)
    {
        using var source = PdfDocument.Open(copied);
        if (source.PageCount == 0)
            return null;
        var from = source.GetPage(1);
        // The clipboard is open to every program, so what comes from it is held to the same rules.
        if (from.GetAnnotations().FirstOrDefault(CanCopy) is not { } annotation)
            return null;

        var page = document.GetPage(pageNumber);
        var visible = page.EffectiveCropBox.Normalize();
        var geometry = AnnotationGeometry.Read(source, annotation);
        // Upright on a page turned another way: turned by as much as the pages differ, clockwise. A
        // note's icon is upright by itself (§12.5.6.4).
        var turn = annotation.Subtype == PdfAnnotationSubtype.Text ? 0 : ((from.Rotation - page.Rotation) % 360 + 360) % 360;
        if (turn != 0)
        {
            geometry = geometry.Turned(turn);
            at ??= ((visible.Left + visible.Right) / 2, (visible.Bottom + visible.Top) / 2);
        }

        if (at is { } point)
        {
            var box = geometry.Rect;
            geometry = annotation.Subtype == PdfAnnotationSubtype.Text
                ? geometry.MovedBy(point.X - box.Left, point.Y - box.Top)
                : geometry.MovedBy(point.X - (box.Left + box.Right) / 2, point.Y - (box.Bottom + box.Top) / 2);
        }
        geometry = geometry.MovedInto(visible);
        if (at == null)
            geometry = ClearOfOthers(geometry, page, visible);

        return AddThread(document, pageNumber, source, annotation, Replies(source, from, annotation), geometry, turn);
    }

    /// <summary>One step lower right, as seen, for each annotation that already has exactly this place.</summary>
    private static AnnotationGeometry ClearOfOthers(AnnotationGeometry geometry, PdfPage page, PdfRectangle visible)
    {
        const double step = 12;
        var (right, down) = page.Rotation switch
        {
            90 => ((0.0, step), (step, 0.0)),
            180 => ((-step, 0.0), (0.0, step)),
            270 => ((0.0, -step), (-step, 0.0)),
            _ => ((step, 0.0), (0.0, -step)),
        };
        var taken = page.GetAnnotations().Select(a => a.Rect.Normalize()).ToList();
        for (var tries = 0; tries < 50 && taken.Any(r => Same(r, geometry.Rect)); tries++)
        {
            var next = geometry.MovedBy(right.Item1 + down.Item1, right.Item2 + down.Item2).MovedInto(visible);
            if (Same(next.Rect, geometry.Rect))
                break; // in the corner already
            geometry = next;
        }
        return geometry;

        static bool Same(PdfRectangle a, PdfRectangle b) =>
            Math.Abs(a.Left - b.Left) < 0.01 && Math.Abs(a.Bottom - b.Bottom) < 0.01
            && Math.Abs(a.Right - b.Right) < 0.01 && Math.Abs(a.Top - b.Top) < 0.01;
    }

    private static PdfAnnotation AddThread(
        PdfDocument target, int pageNumber, PdfDocument source, PdfAnnotation annotation,
        IReadOnlyList<PdfAnnotation> replies, AnnotationGeometry geometry, int turn = 0)
    {
        var cloner = new PdfObjectCloner(target);
        var cloned = new Dictionary<(int, int), PdfReference>();
        var before = AnnotationGeometry.Read(source, annotation).Rect;
        var added = Add(target, pageNumber, source, annotation, geometry, turn, cloner, cloned);

        var copies = new Dictionary<PdfDictionary, PdfAnnotation>(ReferenceEqualityComparer.Instance) { [annotation.RawDictionary] = added };
        var (dx, dy) = (geometry.Rect.Left - before.Left, geometry.Rect.Bottom - before.Bottom);
        foreach (var reply in replies)
        {
            var parent = copies[(PdfDictionary)source.Resolve(reply.RawDictionary.GetOptional("IRT")!)];
            var copy = Add(target, pageNumber, source, reply, AnnotationGeometry.Read(source, reply).MovedBy(dx, dy), 0, cloner, cloned);
            copy.SetReplyTo(target, parent, reply.RawDictionary.GetNameOrNull("RT") == "Group" ? "Group" : "R");
            copies[reply.RawDictionary] = copy;
        }
        return added;
    }

    private static PdfAnnotation Add(
        PdfDocument target, int pageNumber, PdfDocument source, PdfAnnotation annotation, AnnotationGeometry geometry,
        int turn, PdfObjectCloner cloner, Dictionary<(int, int), PdfReference> cloned)
    {
        var from = annotation.RawDictionary;
        var copy = new PdfDictionary();
        foreach (var key in Kept)
            if (from.GetOptional(key) is { } value && cloner.CloneObject(source, value, cloned) is var kept and not PdfNull)
                copy[key] = kept;
        geometry.ApplyTo(copy);
        if (turn != 0 && copy.GetOptional("RD") is { } inset && target.Resolve(inset) is PdfArray { Count: 4 } sides)
            // Left, top, right, bottom (§12.5.6.8); a quarter turn clockwise makes the bottom the left.
            copy["RD"] = new PdfArray(Enumerable.Range(0, 4).Select(i => target.Resolve(sides[(i + 4 - turn / 90) % 4])).ToArray());

        copy.SetInt("F", (int)((PdfAnnotationFlags)from.GetInt("F", 0) & ~Cleared));
        copy.SetString("NM", $"excise-{Guid.NewGuid():N}");
        copy.SetString("M", PdfDate.Format(DateTimeOffset.UtcNow));

        // Only the normal appearance (§12.5.5): the others are for buttons.
        if (from.GetOptional("AP") is { } ap && source.Resolve(ap) is PdfDictionary appearances
            && appearances.GetOptional("N") is { } normal
            && cloner.CloneObject(source, normal, cloned) is var look and not PdfNull)
        {
            var resolved = target.Resolve(look);
            var forms = resolved is PdfStream form
                ? [form]
                : ((resolved as PdfDictionary)?.Select(e => target.Resolve(e.Value)).OfType<PdfStream>() ?? []).ToArray();
            foreach (var one in forms)
            {
                foreach (var tie in AppearanceTies)
                    one.Remove(tie);
                if (turn != 0)
                    one["Matrix"] = TurnedMatrix(target, one, turn);
            }
            copy["AP"] = new PdfDictionary { ["N"] = resolved is PdfStream && look is not PdfReference ? target.AddIndirectObject(look) : look };
        }

        return geometry.Card is { } card
            ? PdfAnnotationAuthoring.AttachTextAnnotationWithPopup(target, pageNumber, copy, open: false, card)
            : PdfAnnotationAuthoring.AttachAnnotation(target, pageNumber, copy);
    }

    /// <summary>The appearance's <c>/Matrix</c>, then a clockwise turn. A reader fits the result to <c>/Rect</c> (§12.5.5).</summary>
    private static PdfArray TurnedMatrix(PdfDocument document, PdfStream form, int turn)
    {
        double[] m = [1, 0, 0, 1, 0, 0];
        if (form.GetOptional("Matrix") is { } value && document.Resolve(value) is PdfArray { Count: 6 } matrix)
            for (var i = 0; i < 6; i++)
                m[i] = matrix.GetNumber(i);
        for (var i = 0; i < 6; i += 2)
            (m[i], m[i + 1]) = AnnotationGeometry.Turn(m[i], m[i + 1], turn);
        return new PdfArray(m.Select(v => (PdfObject)new PdfReal(v)).ToArray());
    }

    /// <summary>The replies to an annotation, and to those (§12.5.6.2), each after the one it answers.</summary>
    private static List<PdfAnnotation> Replies(PdfDocument document, PdfPage page, PdfAnnotation annotation)
    {
        var thread = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance) { annotation.RawDictionary };
        var left = page.GetAnnotations().Where(a => a.RawDictionary.GetOptional("IRT") != null).ToList();
        var replies = new List<PdfAnnotation>();
        while (left.FirstOrDefault(a =>
                   document.Resolve(a.RawDictionary.GetOptional("IRT")!) is PdfDictionary parent && thread.Contains(parent)) is { } next)
        {
            left.Remove(next);
            if (thread.Add(next.RawDictionary))
                replies.Add(next);
        }
        return replies;
    }
}
