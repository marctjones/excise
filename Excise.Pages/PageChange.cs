using Excise.Core.Document;

namespace Excise.Pages;

/// <summary>Puts a list of changes in the place of the one before.</summary>
internal static class PageChange
{
    private const int MaxAuthorLength = 1_000;

    internal static Message Answer(PageProgram program, PageQuestion asked)
    {
        var changes = asked.List("changes");
        if (changes.Count > PageProgram.MaxChanges)
            return program.Fail("too-large");
        if (changes.Count > 0 && !program.File.CanChange)
            return Refuse(program, new ChangeRefusedException("unsupported"));

        SortedSet<int> changed;
        try
        {
            changed = program.File.Change(changes);
        }
        catch (ChangeRefusedException ex)
        {
            return Refuse(program, ex);
        }

        foreach (var page in changed)
            program.Drawn.Forget(page + 1);
        return PageProgram.Ok(json =>
        {
            PageOpen.WritePages(json, program.File.Sizes, program.File.Labels);
            json.WriteStartArray("changed");
            foreach (var page in changed)
                json.WriteNumberValue(page);
            json.WriteEndArray();
            json.WriteString("signatures", program.File.Signatures);
        });
    }

    private static Message Refuse(PageProgram program, ChangeRefusedException ex)
    {
        program.Log($"change {ex.Change}", ex.InnerException ?? ex);
        return PageProgram.Ok(json =>
        {
            json.WriteString("error", "failed");
            json.WriteNumber("change", ex.Change);
            if (ex.Why != null)
                json.WriteString("why", ex.Why);
        });
    }

    /// <summary>Make one change. All of it is read and checked before the document is touched.</summary>
    /// <returns>The page it is on, from 0.</returns>
    internal static int Apply(Marks marks, PageQuestion change) => change.Text("do") switch
    {
        "highlight" => Highlight(marks, change),
        "note" => Note(marks, change),
        "set-mark" => marks.Set(Name(change), change.Has("text") ? Text(change) : null, change.ColorOrNull("color"), change.TimeOrNull("when")),
        "remove-mark" => marks.Remove(Name(change)),
        _ => throw new ChangeRefusedException("unsupported"),
    };

    private static int Highlight(Marks marks, PageQuestion change)
    {
        var page = Page(marks, change);
        var boxes = change.List("boxes").Select(box => new PageQuestion(box).Box()).ToList();
        if (boxes.Count is 0 or > PageProgram.MaxLinkBoxes)
            throw new InvalidDataException($"A highlight has {boxes.Count} boxes.");
        marks.AddHighlight(NewName(marks, change), page, boxes, change.ColorOrNull("color"), Text(change), Made(change));
        return page.PageNumber - 1;
    }

    private static int Note(Marks marks, PageQuestion change)
    {
        var page = Page(marks, change);
        double x = change.Number("x"), y = change.Number("y");
        if (Math.Max(Math.Abs(x), Math.Abs(y)) > PageProgram.MaxNumber)
            throw new InvalidDataException("The note is nowhere.");
        marks.AddNote(NewName(marks, change), page, x, y, change.ColorOrNull("color"), Text(change), Made(change));
        return page.PageNumber - 1;
    }

    private static PdfPage Page(Marks marks, PageQuestion change)
    {
        var page = change.WholeNumber("page");
        return page >= 0 && page < marks.Document.PageCount
            ? marks.Document.GetPage(page + 1)
            : throw new ChangeRefusedException("no-such-page");
    }

    private static string Name(PageQuestion change) => change.Text("mark");

    private static string NewName(Marks marks, PageQuestion change)
    {
        var name = Name(change);
        return name.StartsWith("new-", StringComparison.Ordinal) && name.Length <= PageProgram.MaxMarkNameLength && !marks.IsNew(name)
            ? name
            : throw new InvalidDataException("A new mark needs a name of its own that begins with new-.");
    }

    private static string Text(PageQuestion change) => NotTooLong(change.TextOrNull("text") ?? "", PageProgram.MaxTextLength);

    private static Made Made(PageQuestion change) =>
        new(change.TextOrNull("author") is { } author ? NotTooLong(author, MaxAuthorLength) : null, change.TimeOrNull("when"));

    private static string NotTooLong(string text, int most) =>
        text.Length <= most || text.EnumerateRunes().Count() <= most ? text : throw new ChangeRefusedException("too-long");
}
