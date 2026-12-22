using Excise.Core.Document;
using Excise.Core.Redaction;
using ReactiveUI;

namespace Excise.App.Models;

/// <summary>One match in the review list (#2568), ticked to be marked.</summary>
internal sealed class ReviewedMatch(FoundTextMatch match) : ReactiveObject
{
    private bool _isTicked = true;

    public FoundTextMatch Match { get; } = match;

    public bool IsTicked
    {
        get => _isTicked;
        set
        {
            this.RaiseAndSetIfChanged(ref _isTicked, value);
            this.RaisePropertyChanged(nameof(AccessibleName));
        }
    }

    public string Before => Match.Before.TrimStart();
    public string Text => Match.Text;
    public string After => Match.After.TrimEnd();
    public string PageText => $"p.{Match.PageNumber}";

    /// <summary>Said when the match is not plain visible page text.</summary>
    public string Tag => Match.IsHidden ? "Hidden on the page" : Match.Place switch
    {
        TextMatchPlace.FormField => "Form field",
        TextMatchPlace.Comment => "Comment",
        _ => string.Empty,
    };

    public bool HasTag => Tag.Length > 0;

    /// <summary>What a screen reader says for the row.</summary>
    public string AccessibleName =>
        $"{(IsTicked ? "Ticked" : "Not ticked")}, page {Match.PageNumber}{(HasTag ? ", " + Tag.ToLowerInvariant() : "")}: {Before}{Text}{After}";

    /// <summary>Where the page draws it, one area per line.</summary>
    public IReadOnlyList<PdfPageRect> Areas { get; } =
        match.Boxes.Select(box => PdfPageRect.FromContentPoints(match.PageNumber, box)).ToArray();
}

/// <summary>Something the review could not list as a match, for the user to look at (#2568).</summary>
/// <param name="Text">What it is.</param>
/// <param name="Pages">The pages it is on. Show goes to them in turn.</param>
/// <param name="Area">Where on the page, when that is known.</param>
internal sealed record ReviewNote(string Text, IReadOnlyList<int> Pages, PdfPageRect? Area = null)
{
    /// <summary>The page Show goes to from <paramref name="currentPage"/>: the next one, or the first again.</summary>
    public int NextPage(int currentPage)
    {
        foreach (var page in Pages)
            if (page > currentPage) return page;
        return Pages[0];
    }

    public string ShowName => $"Show: {Text}";
}
