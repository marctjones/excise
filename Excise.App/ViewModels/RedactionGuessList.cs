using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using Excise.App.Localization;
using Excise.App.Models;
using Excise.Core.Redaction.Recovery;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>A word that could have stood in a box or gap, and what speaks for it. It was not read from the file.</summary>
internal sealed class RedactionGuess : ReactiveObject
{
    private bool _isRuledOut;
    private bool _isPick;

    public required string Word { get; init; }

    /// <summary>"Miller?": a guess never stands without its question mark.</summary>
    public string WordText => RedactionAuditWords.Guess(Word);

    public required string Reasons { get; init; }

    /// <summary>The reader said that it can't be this one.</summary>
    public bool IsRuledOut
    {
        get => _isRuledOut;
        internal set
        {
            this.RaiseAndSetIfChanged(ref _isRuledOut, value);
            this.RaisePropertyChanged(nameof(State));
        }
    }

    /// <summary>The reader thinks it is this one. It is still a guess.</summary>
    public bool IsPick
    {
        get => _isPick;
        internal set
        {
            this.RaiseAndSetIfChanged(ref _isPick, value);
            this.RaisePropertyChanged(nameof(State));
        }
    }

    public string State => IsPick ? Strings.RedactionAudit_YourPick : IsRuledOut ? Strings.RedactionAudit_RuledOut : string.Empty;

    public string AutomationName => string.Join(", ", new[] { WordText, Reasons, State }.Where(t => t.Length > 0));
}

/// <summary>
/// The guesses for one box of the Redactions pane, the likeliest first. The chosen one is tried out in the box on the
/// page. Picks and words ruled out are kept until the next check, and written nowhere.
/// </summary>
internal sealed class RedactionGuessList : ViewModelBase
{
    /// <summary>Guesses listed before the reader asks for the rest.</summary>
    internal const int ShownFirst = 5;

    private readonly IReadOnlyList<RedactionGuess> _all;
    private readonly int _fitting;
    private RedactionGuess? _chosen;
    private bool _showsAll;

    public RedactionGuessList(IReadOnlyList<RedactionGuess> guesses, int fitting, int tested)
    {
        _all = guesses;
        _fitting = fitting;
        TagText = RedactionAuditWords.WordsFit(fitting);
        Summary = tested > 0 ? RedactionAuditWords.WordsFitOf(fitting, tested) : TagText;
        PickCommand = ReactiveCommand.Create(TogglePick);
        RuleOutCommand = ReactiveCommand.Create(ToggleRuledOut);
        ShowAllCommand = ReactiveCommand.Create(() =>
        {
            _showsAll = true;
            this.RaisePropertyChanged(nameof(Shown));
            this.RaisePropertyChanged(nameof(HasMore));
        });
    }

    public ReactiveCommand<Unit, Unit> PickCommand { get; }

    public ReactiveCommand<Unit, Unit> RuleOutCommand { get; }

    public ReactiveCommand<Unit, Unit> ShowAllCommand { get; }

    /// <summary>Another word is tried out, or the reader picked one or ruled one out.</summary>
    public event EventHandler? Updated;

    public IReadOnlyList<RedactionGuess> Shown => _showsAll ? _all : _all.Take(ShownFirst).ToList();

    public bool HasMore => !_showsAll && _all.Count > ShownFirst;

    public string MoreText => RedactionAuditWords.More(_all.Count - ShownFirst);

    /// <summary>"7 of 1,200 words fit": how much the list is worth.</summary>
    public string Summary { get; }

    /// <summary>"7 words fit".</summary>
    public string TagText { get; }

    public int Fitting => _fitting;

    /// <summary>The first words, for the row in the list.</summary>
    public string Preview => RedactionAuditWords.GuessedWords(_all.Take(ShownFirst).Select(g => g.WordText));

    public RedactionGuess? Pick => _all.FirstOrDefault(g => g.IsPick);

    /// <summary>The guess that is tried out in the box; null for none.</summary>
    public RedactionGuess? Chosen
    {
        get => _chosen;
        set
        {
            if (ReferenceEquals(value, _chosen))
                return;
            _chosen = value;
            Tell();
        }
    }

    public bool HasChosen => _chosen != null;

    public string PickText => _chosen is { IsPick: true } ? Strings.RedactionAudit_UndoPick : Strings.RedactionAudit_MyPick;

    public string RuleOutText => _chosen is { IsRuledOut: true } ? Strings.RedactionAudit_BringBack : Strings.RedactionAudit_RuleOut;

    private void TogglePick()
    {
        if (_chosen is not { } chosen)
            return;
        var pick = !chosen.IsPick;
        foreach (var guess in _all)
            guess.IsPick = pick && ReferenceEquals(guess, chosen);
        if (pick)
            chosen.IsRuledOut = false;
        Tell();
    }

    private void ToggleRuledOut()
    {
        if (_chosen is not { } chosen)
            return;
        chosen.IsRuledOut = !chosen.IsRuledOut;
        chosen.IsPick = false;
        Tell();
    }

    private void Tell()
    {
        this.RaisePropertyChanged(nameof(Chosen));
        this.RaisePropertyChanged(nameof(HasChosen));
        this.RaisePropertyChanged(nameof(PickText));
        this.RaisePropertyChanged(nameof(RuleOutText));
        Updated?.Invoke(this, EventArgs.Empty);
    }
}
