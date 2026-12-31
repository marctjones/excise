using Excise.Content.Text;
using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Primitives;
using Excise.Redaction.Fields;
using Excise.Redaction.Glyphs;

namespace Excise.Redaction.Matching;

/// <summary>Tells the letters a form field or an annotation shows from those the page's own content draws.</summary>
internal static class InteractiveLetters
{
    /// <summary>Whether a form field or an annotation shows <paramref name="letter"/>.</summary>
    internal static bool Is(Letter letter) =>
        letter.FontName.StartsWith("AcroForm:", StringComparison.Ordinal)
        || letter.FontName.StartsWith("Annotation:", StringComparison.Ordinal);

    /// <summary>
    /// True when every letter in a match was synthesized from something OTHER
    /// than the content stream — an AcroForm widget value or FreeText
    /// annotation content (#660) — meaning there is no content-stream glyph
    /// for <see cref="PdfPageRedactionExtensions.RedactArea"/>'s glyph/image passes to find.
    /// These route to <see cref="InteractiveRedactionScrubber"/> directly
    /// instead, which removes the underlying field value/appearance or
    /// annotation object.
    /// </summary>
    internal static bool AreAll(IReadOnlyList<Letter> letters) =>
        letters.Count > 0 && letters.All(Is);
}

/// <summary>The field or annotation that holds a match, as the keys of its dictionaries.</summary>
internal sealed record InteractiveOwner(bool IsField, IReadOnlyList<object> Keys);

/// <summary>Finds the field or annotation a match's letters come from.</summary>
internal sealed class InteractiveOwners(PdfPage page, string term, RedactionOptions options)
{
    private IReadOnlyList<PdfField>? _fields;
    private IReadOnlyList<PdfAnnotation>? _annotations;

    public InteractiveOwner? Of(IReadOnlyList<Letter> match)
    {
        if (!InteractiveLetters.AreAll(match)) return null;
        var centre = RedactionBoxes.CentreOf(match);
        _fields ??= Read(page.GetFormFieldsWithWidgetsOnPage);
        if (match[0].FontName.StartsWith("AcroForm:", StringComparison.Ordinal))
        {
            var widget = match.Select(l => l.SourceWidget).FirstOrDefault(w => w != null);
            var field = widget != null
                ? _fields.FirstOrDefault(f => DictionariesOf(f).Any(d => KeptCarriers.KeyOf(d).Equals(KeptCarriers.KeyOf(widget))))
                : Best(_fields.Where(f => RectsOf(f).Any(r => Contains(r, centre))),
                    f => string.Join("\n", new[] { f.Value ?? f.DefaultValue }.Concat(f.Options ?? [])));
            if (field != null)
                return new InteractiveOwner(true, DictionariesOf(field).Select(KeptCarriers.KeyOf).Distinct().ToList());
            return widget != null ? new InteractiveOwner(true, [KeptCarriers.KeyOf(widget)]) : null;
        }

        _annotations ??= Read(page.GetAnnotations);
        var annotation = Best(
            _annotations.Where(a => a.Subtype != PdfAnnotationSubtype.Widget && Contains(a.Rect, centre)
                                    && match[0].FontName == $"Annotation:{a.Subtype}"),
            a => a.Contents);
        return annotation == null ? null : new InteractiveOwner(false, [KeptCarriers.KeyOf(annotation.RawDictionary)]);
    }

    // Of several under the match, the one whose text holds the term.
    private T? Best<T>(IEnumerable<T> candidates, Func<T, string?> text) where T : class
    {
        var all = candidates.ToList();
        return all.Find(c => text(c) is { } value
                             && TermMatch.Holds(value, [term], options.Rules))
               ?? all.FirstOrDefault();
    }

    private static IEnumerable<PdfDictionary> DictionariesOf(PdfField field) =>
        field.WidgetDictionaries.Prepend(field.RawDictionary);

    private IEnumerable<PdfRectangle> RectsOf(PdfField field) => field.Widgets.Count > 0
        ? field.Widgets.Where(w => w.PageNumber == page.PageNumber).Select(w => w.Rect)
        : field.Rect is { } rect ? [rect] : [];

    private static bool Contains(PdfRectangle rect, (double X, double Y) point) =>
        rect.Normalize() is var r && point.X >= r.Left - 1 && point.X <= r.Right + 1
        && point.Y >= r.Bottom - 1 && point.Y <= r.Top + 1;

    private static IReadOnlyList<T> Read<T>(Func<IReadOnlyList<T>> read)
    {
        try { return read(); }
        // Harmless: the match itself was read and is offered and removed as page text; only its owner is unknown.
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return []; }
    }
}
