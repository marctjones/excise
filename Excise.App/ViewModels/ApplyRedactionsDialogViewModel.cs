using System;
using System.Reactive;
using Excise.App.Models;
using Excise.Core.Redaction;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The "Apply Redactions" dialog (#2464): the redaction-matching choices sit
/// where a redaction is applied, not in Settings. It starts from the user's
/// saved <see cref="RedactionPreferences"/>, and <see cref="ApplyTo"/> folds the
/// choices back into a copy of them, so the next apply starts from the same
/// values and every other redaction preference is left as it was.
/// </summary>
internal sealed class ApplyRedactionsDialogViewModel : ReactiveObject
{
    private bool _wholeWord;
    private bool _matchHyphenAsSpace;
    private bool _matchClosedCompounds;
    private bool _ignoreAccents;
    private bool _matchWordForms;
    private bool _keepAttachments;
    private bool _hideWidth;

    public ApplyRedactionsDialogViewModel(RedactionPreferences preferences, int pendingCount, int searchMatchCount = 0, bool hasWords = false)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        _wholeWord = preferences.WholeWord;
        _matchHyphenAsSpace = preferences.MatchHyphenAsSpace;
        _matchClosedCompounds = preferences.MatchClosedCompounds;
        _ignoreAccents = preferences.IgnoreAccents;
        _matchWordForms = preferences.MatchWordForms;
        _keepAttachments = preferences.KeepAttachments;
        _hideWidth = HidesWidth(preferences);
        CanHideWidth = hasWords && !HidesWidth(preferences with { Width = RedactionOptions.Default.Width });
        PendingCount = pendingCount;
        SearchMatchCount = searchMatchCount;

        ConfirmCommand = ReactiveCommand.Create(() =>
        {
            Confirmed = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        });
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>How many marked areas the copy removes.</summary>
    public int PendingCount { get; }

    /// <summary>How many of them were marked from a search (#2569). Those keep the search's own matching choices.</summary>
    public int SearchMatchCount { get; }

    /// <summary>The matching choices apply to the text under drawn areas, so they are offered when there are any.</summary>
    public bool HasAreas => PendingCount > SearchMatchCount;

    public string MatchingLabel => SearchMatchCount > 0 ? Strings.MatchTheTextUnderTheAreas : Strings.MatchTheMarkedText;

    /// <summary>The dialog's heading.</summary>
    public string Heading => UiText.Plural(nameof(Strings.ApplyRedactionsToACopy_Other), PendingCount);

    public bool WholeWord
    {
        get => _wholeWord;
        set => this.RaiseAndSetIfChanged(ref _wholeWord, value);
    }

    public bool MatchHyphenAsSpace
    {
        get => _matchHyphenAsSpace;
        set
        {
            this.RaiseAndSetIfChanged(ref _matchHyphenAsSpace, value);
            this.RaisePropertyChanged(nameof(MoreMatchingHeader));
        }
    }

    public bool MatchClosedCompounds
    {
        get => _matchClosedCompounds;
        set
        {
            this.RaiseAndSetIfChanged(ref _matchClosedCompounds, value);
            this.RaisePropertyChanged(nameof(MoreMatchingHeader));
        }
    }

    public bool IgnoreAccents
    {
        get => _ignoreAccents;
        set => this.RaiseAndSetIfChanged(ref _ignoreAccents, value);
    }

    public bool MatchWordForms
    {
        get => _matchWordForms;
        set
        {
            this.RaiseAndSetIfChanged(ref _matchWordForms, value);
            this.RaisePropertyChanged(nameof(MoreMatchingHeader));
        }
    }

    /// <summary>
    /// #2492: the header of the folded-away matching options. It says how many are on, so a choice
    /// that changes what is removed never sits out of sight unannounced.
    /// </summary>
    public string MoreMatchingHeader
    {
        get
        {
            var on = (MatchHyphenAsSpace ? 1 : 0) + (MatchClosedCompounds ? 1 : 0) + (MatchWordForms ? 1 : 0);
            return on == 0 ? Strings.MoreWaysToMatch : UiText.Format(Strings.MoreWaysToMatchOn, on);
        }
    }

    public bool KeepAttachments
    {
        get => _keepAttachments;
        set => this.RaiseAndSetIfChanged(ref _keepAttachments, value);
    }

    /// <summary>Whether to offer <see cref="HideWidth"/>: there are marked words (a drawn area keeps its own box), and
    /// the profile doesn't hide their width already.</summary>
    public bool CanHideWidth { get; }

    /// <summary>Whether a removed word leaves no trace of its width; the rest of its line moves.</summary>
    public bool HideWidth
    {
        get => _hideWidth;
        set => this.RaiseAndSetIfChanged(ref _hideWidth, value);
    }

    private static bool HidesWidth(RedactionPreferences preferences) =>
        preferences.ToOptions().Width is WidthPolicy.FixedMarker or WidthPolicy.CloseGap;

    /// <summary>True when the user chose to continue rather than cancel.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>Raised when the dialog should close; the window's code-behind closes it (#1992).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Continue: record the confirmation and close.</summary>
    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    /// <summary>Cancel: close without applying anything.</summary>
    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    /// <summary>
    /// A copy of <paramref name="preferences"/> carrying this dialog's choices.
    /// Profile and carrier policies are copied unchanged, and so is the width unless <see cref="HideWidth"/> changed.
    /// </summary>
    public RedactionPreferences ApplyTo(RedactionPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return preferences with
        {
            WholeWord = WholeWord,
            MatchHyphenAsSpace = MatchHyphenAsSpace,
            MatchClosedCompounds = MatchClosedCompounds,
            IgnoreAccents = IgnoreAccents,
            MatchWordForms = MatchWordForms,
            KeepAttachments = KeepAttachments,
            Width = !CanHideWidth || HideWidth == HidesWidth(preferences) ? preferences.Width
                : HideWidth ? WidthPolicy.FixedMarker : RedactionOptions.Default.Width,
        };
    }
}
