using System.Globalization;
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Core.Writing;
using Excise.Objects.Primitives;

namespace Excise.Pages;

/// <summary>Who made a mark and when, as far as the caller says.</summary>
internal readonly record struct Made(string? Author, DateTimeOffset? When);

/// <summary>A mark on a page and the name the caller knows it by.</summary>
internal readonly record struct Mark(string Name, PdfAnnotation Annotation);

/// <summary>
/// The marks of a document: highlights, notes and other comments. One of the file's own has its object number for a
/// name, which is the same whenever the same bytes are opened. One without a number, because it is written in the
/// page's list itself, has the name of its page and its place there. <c>/NM</c> is not used: it can be missing or repeated.
/// </summary>
/// <remarks>Nothing here asks the clock or makes a random name, so the same changes give the same marks.</remarks>
internal sealed class Marks(PdfDocument document) : IDisposable
{
    private const double CardWidth = 200;
    private const double CardHeight = 100;

    /// <summary>What a mark says, with formatting and without, who wrote it and what about.</summary>
    private static readonly string[] Words = ["Contents", "RC", "T", "Subj"];

    private readonly Dictionary<string, (int Object, int Page)> _new = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _newNames = [];
    private readonly HashSet<PdfDictionary> _newMarks = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The names of marks without a number on the pages that were changed, from before: their places in the list
    /// move when one is taken out. A changed page stays in memory, so its dictionaries stay the same ones.
    /// </summary>
    private readonly Dictionary<int, Dictionary<PdfDictionary, string>> _placesBefore = [];

    private readonly PdfIncrementalUpdate? _update;
    private readonly bool _isLimited;
    private readonly bool _isPdfA;

    /// <summary>The marks of a signed file, to be added to its end.</summary>
    /// <param name="isLimited">A signer allowed comments, and no other change to what the file has.</param>
    internal Marks(PdfIncrementalUpdate update, bool isLimited) : this(update.Document) =>
        (_update, _isLimited, _isPdfA, CanAppend) = (update, isLimited, update.Document.TargetsPdfA, true);

    internal PdfDocument Document => document;

    /// <summary>Whether the changes so far can be added to the end of the file and leave its signatures valid.</summary>
    internal bool CanAppend { get; private set; }

    /// <summary>Whether words of the file's own marks were removed or replaced. Adding to its end leaves them in it.</summary>
    internal bool TookWordsAway { get; private set; }

    internal void Append(Stream output) => _update!.WriteTo(output);

    public void Dispose()
    {
        _update?.Dispose();
        document.Dispose();
    }

    internal bool IsNew(string name) => _new.ContainsKey(name);

    /// <summary>The marks of a page, in the order of the file.</summary>
    /// <param name="page">From 0.</param>
    internal IEnumerable<Mark> On(int page)
    {
        foreach (var (name, dictionary) in Named(page))
            if (PdfAnnotationParser.ParseOne(document, dictionary, null) is { } annotation && IsMark(annotation))
                yield return new Mark(name, annotation);
    }

    internal void AddHighlight(string name, PdfPage page, List<PageShown.Box> boxes, (double, double, double)? color, string text, Made made)
    {
        var (red, green, blue) = color ?? (1, 1, 0);
        var lines = boxes.Select(box => PageShown.InPage(page, box)).ToList();
        if (lines.Exists(line => !(line.Width > 0 && line.Height > 0)))
            throw new InvalidDataException("A box has no size.");
        Hold(page.PageNumber - 1);
        var highlight = document.AddHighlightAnnotation(page.PageNumber, lines, text, made.Author, red, green, blue).RawDictionary;
        Finish(name, page, highlight, made);
    }

    internal void AddNote(string name, PdfPage page, double x, double y, (double, double, double)? color, string text, Made made)
    {
        // A note's sign stays upright and hangs from the upper left corner of its /Rect, however the page is turned.
        var corner = PageShown.InPage(page, new PageShown.Box(x, y, x, y));
        const double size = PdfAnnotation.TextIconSize;
        var sign = new PdfRectangle(corner.Left, corner.Bottom - size, corner.Left + size, corner.Bottom);
        // Other readers show the text in the card, which stays closed.
        var card = AnnotationGeometry.KeepOnPage(
            new PdfRectangle(sign.Right, sign.Top - CardHeight, sign.Right + CardWidth, sign.Top), page);
        Hold(page.PageNumber - 1);
        // The engine refuses a note without a text; a person can place one and write later.
        var note = document.AddTextAnnotation(page.PageNumber, sign, "-", made.Author, popupRect: card).RawDictionary;
        note.SetString("Contents", text);
        if (color is { } rgb)
        {
            SetColor(note, rgb);
            DrawAnew(note);
        }
        Finish(name, page, note, made);
    }

    /// <returns>The page the mark is on, from 0.</returns>
    internal int Set(string name, string? text, (double, double, double)? color, DateTimeOffset? when)
    {
        var (page, annotation) = Find(name);
        if (KindOf(annotation) == "other")
            throw new ChangeRefusedException("unsupported");
        if (annotation.IsLocked || annotation.IsReadOnly || (text != null && annotation.IsContentsLocked))
            throw new ChangeRefusedException("read-only");
        Hold(page);

        var mark = annotation.RawDictionary;
        IncludeMark(page, mark);
        if (text != null)
        {
            if (text != annotation.Contents)
                NoteWordsTakenFrom(mark);
            mark.SetString("Contents", text);
            // The same text with its formatting, and a copy that some programs put in the card.
            mark.Remove("RC");
            if (mark.ResolveDictionary(document, "Popup") is { } card)
            {
                IncludeMark(page, card);
                card.Remove("Contents");
                card.Remove("RC");
            }
        }
        if (color is { } rgb)
        {
            SetColor(mark, rgb);
            // An answer to another mark shows no sign of its own.
            if (!annotation.IsReply)
                DrawAnew(mark);
        }
        SetTime(mark, "M", when);
        return page;
    }

    /// <summary>Take a mark out, with the answers to it.</summary>
    /// <returns>The page it was on, from 0.</returns>
    internal int Remove(string name)
    {
        var (page, annotation) = Find(name);
        if (annotation.IsLocked || annotation.IsReadOnly)
            throw new ChangeRefusedException("read-only");
        Hold(page);
        var before = Dictionaries(page);
        document.RemoveAnnotationThread(page + 1, annotation);
        foreach (var gone in before.Except(Dictionaries(page), ReferenceEqualityComparer.Instance).Cast<PdfDictionary>())
            NoteWordsTakenFrom(gone);
        IncludeList(page);
        return page;
    }

    internal static string KindOf(PdfAnnotation annotation) => annotation.Subtype switch
    {
        PdfAnnotationSubtype.Highlight => "highlight",
        PdfAnnotationSubtype.Text => "note",
        PdfAnnotationSubtype.Underline or PdfAnnotationSubtype.Squiggly => "underline",
        PdfAnnotationSubtype.StrikeOut => "strike",
        _ => "other",
    };

    /// <summary>What a person sees as a mark: no link or field, nothing hidden, and not a part of another mark.</summary>
    private bool IsMark(PdfAnnotation annotation) =>
        PdfAnnotationParser.IsReviewSubtype(annotation.Subtype)
        && (annotation.Flags & PdfAnnotationFlags.Hidden) == 0
        && !PdfCommentInventory.IsStateCarrier(annotation)
        && !(annotation.RawDictionary.ContainsKey("IRT") && annotation.RawDictionary.ResolveName(document, "RT") == "Group");

    private (int Page, PdfAnnotation Annotation) Find(string name)
    {
        var page = _new.TryGetValue(name, out var made) ? made.Page : PageOf(name);
        if (page >= 0 && page < document.PageCount)
            foreach (var (other, dictionary) in Named(page))
                if (other == name && PdfAnnotationParser.ParseOne(document, dictionary, null) is { } annotation && IsMark(annotation))
                    return (page, annotation);
        throw new ChangeRefusedException("no-such-mark");
    }

    /// <summary>The page of one of the file's own marks, or -1.</summary>
    private int PageOf(string name)
    {
        var parts = name.Split('-');
        if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var second))
            return -1;
        if (parts[0].StartsWith('p'))
            return int.TryParse(parts[0].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var page) ? page : -1;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            return -1;
        var reference = new PdfReference(number, second);
        for (var i = 0; i < document.PageCount; i++)
            if (List(i)?.Any(entry => reference.Equals(entry)) == true)
                return i;
        return -1;
    }

    private PdfArray? List(int page) => document.GetPage(page + 1).Dictionary.ResolveArray(document, "Annots");

    private IEnumerable<(string Name, PdfDictionary Dictionary)> Named(int page)
    {
        if (List(page) is not { } list)
            yield break;
        _placesBefore.TryGetValue(page, out var before);
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < list.Count; i++)
        {
            if (document.Resolve(list[i]) is not PdfDictionary dictionary || !seen.Add(dictionary))
                continue;
            if (list[i] is not PdfReference reference)
                yield return (before?.GetValueOrDefault(dictionary) ?? Place(page, i), dictionary);
            else
                yield return (_newNames.GetValueOrDefault(reference.ObjectNum)
                    ?? string.Create(CultureInfo.InvariantCulture, $"{reference.ObjectNum}-{reference.Generation}"), dictionary);
        }
    }

    private static string Place(int page, int index) => string.Create(CultureInfo.InvariantCulture, $"p{page}-{index}");

    /// <summary>Call before a page's marks change.</summary>
    private void Hold(int page)
    {
        if (_placesBefore.ContainsKey(page))
            return;
        var places = new Dictionary<PdfDictionary, string>(ReferenceEqualityComparer.Instance);
        if (List(page) is { } list)
            for (var i = 0; i < list.Count; i++)
                if (list[i] is PdfDictionary dictionary)
                    places.TryAdd(dictionary, Place(page, i));
        _placesBefore[page] = places;
    }

    private void Finish(string name, PdfPage page, PdfDictionary mark, Made made)
    {
        foreach (var part in new[] { mark, mark.ResolveDictionary(document, "Popup") })
        {
            part?.Remove("NM");
            if (part != null)
                SetTime(part, "M", made.When);
        }
        SetTime(mark, "CreationDate", made.When);
        _newMarks.Add(mark);
        IncludeList(page.PageNumber - 1);
        if (_isPdfA)
            IncludeUpkeep();

        // A new mark is one of the last in the list, before its card.
        var list = List(page.PageNumber - 1)!;
        var at = list.Count - 1;
        while (!ReferenceEquals(document.Resolve(list[at]), mark))
            at--;
        var reference = (PdfReference)list[at];
        _new[name] = (reference.ObjectNum, page.PageNumber - 1);
        _newNames[reference.ObjectNum] = name;
    }

    private IEnumerable<PdfDictionary> Dictionaries(int page) =>
        List(page)?.Select(document.Resolve).OfType<PdfDictionary>().ToList() ?? [];

    /// <summary>An existing mark, or the list it is written in, goes to the end of a signed file. A new one is found from its page.</summary>
    private void IncludeMark(int page, PdfDictionary mark)
    {
        if (_update == null)
            return;
        // Not mark.ObjectNumber: one from an object stream has none.
        if (document.FindObjectNumber(mark) is { } number)
            _update.Include(number);
        else
            IncludeList(page);
    }

    private void IncludeList(int page)
    {
        if (_update == null)
            return;
        if (document.GetPage(page + 1).Dictionary.GetOptional("Annots") is PdfReference list)
            _update.Include(list.ObjectNum);
        else if (document.GetPageReference(page + 1) is { } itself)
            _update.Include(itself.ObjectNum);
        else
            CanAppend = false; // The page is written inside another object.
    }

    /// <summary>What a new mark changed to keep a PDF/A file one, or to take back its claim (<c>PdfAUpkeep</c>).</summary>
    private void IncludeUpkeep()
    {
        if (document.Catalog.ResolveStream(document, "Metadata") is { IsPristine: false } metadata)
            _update!.Include(metadata);
        if (document.Catalog.IsPristineThroughout)
            return;
        // It is neither a comment nor an answer, so it would break the signature of who allowed only those.
        if (_isLimited)
            CanAppend = false;
        else
            _update!.Include(document.Trailer.Get<PdfReference>("Root").ObjectNum);
    }

    private void NoteWordsTakenFrom(PdfDictionary mark) =>
        TookWordsAway |= !_newMarks.Contains(mark) && Words.Any(key => document.Resolve(mark.GetOptional(key) ?? PdfNull.Instance) is
                PdfString { Bytes.Length: > 0 } or PdfStream);

    private static void SetTime(PdfDictionary part, string key, DateTimeOffset? when)
    {
        if (when is { } time)
            part.SetString(key, PdfDate.Format(time));
        else
            part.Remove(key);
    }

    private static void SetColor(PdfDictionary mark, (double Red, double Green, double Blue) color) =>
        mark["C"] = new PdfArray(new PdfReal(color.Red), new PdfReal(color.Green), new PdfReal(color.Blue));

    /// <summary>Make a mark's look anew from what it says of itself.</summary>
    private void DrawAnew(PdfDictionary mark)
    {
        if (PdfAnnotationParser.ParseOne(document, mark, null) is not { } annotation || AnnotationLook.Of(document, annotation) is not { } look)
            return;
        mark["Rect"] = PdfArray.FromRectangle(look.Rect.Left, look.Rect.Bottom, look.Rect.Right, look.Rect.Top);
        mark["AP"] = new PdfDictionary { ["N"] = AnnotationLook.Save(document, look.Form) };
        mark.Remove("AS");
    }
}
