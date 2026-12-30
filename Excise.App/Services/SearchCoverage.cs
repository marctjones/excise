namespace Excise.App.Services;

/// <summary>
/// What a search could not look at, so "no matches" is not taken to mean the text is not there.
/// Pages are 0-based.
/// </summary>
internal sealed class SearchCoverage
{
    private bool _foundText;

    /// <summary>Pages the search could not read, or not to their end (#2385).</summary>
    public SortedSet<int> UnsearchedPages { get; } = [];

    /// <summary>
    /// Pages that show something but hold no text, such as a scan (#2376). A blank page is not one:
    /// there is nothing on it to miss.
    /// </summary>
    public SortedSet<int> PagesWithoutText { get; } = [];

    /// <summary>
    /// The find bar's match count, such as "No matches", with the pages that it does not cover.
    /// </summary>
    public string AddTo(string counter)
    {
        // Every page was read and none has text, a comment or a form value.
        if (PagesWithoutText.Count > 0 && UnsearchedPages.Count == 0 && !_foundText)
            return Strings.ThisDocumentHasNoTextTo;

        var notes = new List<string>(2);
        if (UnsearchedPages.Count > 0)
            notes.Add(UiText.Plural(nameof(Strings.PagesCouldNotBeSearched_Other), UnsearchedPages.Count));
        if (PagesWithoutText.Count > 0)
            notes.Add(UiText.Plural(nameof(Strings.PagesHaveNoTextToSearch_Other), PagesWithoutText.Count));
        return notes.Count == 0 ? counter : $"{counter} ({string.Join(", ", notes)})";
    }

    /// <summary>Records a page that was read.</summary>
    internal void AddRead(int pageIndex, PageTextStore.PageText page, bool hasAnnotationText)
    {
        _foundText |= page.HasText || hasAnnotationText;
        if (page.IsDamaged)
            UnsearchedPages.Add(pageIndex);
        if (page.ShowsOnlyPictures)
            PagesWithoutText.Add(pageIndex);
    }
}
