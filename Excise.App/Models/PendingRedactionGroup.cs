using System.Collections.Generic;
using ReactiveUI;

namespace Excise.App.Models;

/// <summary>The marks made from one search (#2568), removed together or one at a time.</summary>
internal sealed class PendingRedactionGroup(SearchTerm term) : ReactiveObject
{
    private IReadOnlyList<PendingRedaction> _marks = [];
    private bool _isExpanded;

    public SearchTerm Term { get; } = term;

    public IReadOnlyList<PendingRedaction> Marks
    {
        get => _marks;
        internal set
        {
            this.RaiseAndSetIfChanged(ref _marks, value);
            this.RaisePropertyChanged(nameof(Title));
        }
    }

    /// <summary>"Smith (13)".</summary>
    public string Title => $"{Term.Text} ({Marks.Count})";

    public string RulesText => Term.RulesText;
    public bool HasRules => RulesText.Length > 0;
    public string RemoveName => UiText.Format(Strings.RemoveAllMarksOf, Term.Text);

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            this.RaiseAndSetIfChanged(ref _isExpanded, value);
            this.RaisePropertyChanged(nameof(ToggleText));
        }
    }

    public string ToggleText => IsExpanded ? Strings.HideMatches : Strings.ShowMatches;

    public void Toggle() => IsExpanded = !IsExpanded;
}
