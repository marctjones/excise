using System;
using System.Collections.Generic;
using System.Reactive;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>A heading and its list in a <see cref="FindingsDialogViewModel"/>.</summary>
internal sealed record FindingsSection(string Heading, IReadOnlyList<string> Lines);

/// <summary>
/// The dialogs about a hostile or damaged file: what was found, the question before a cleaned copy, and what the
/// copy lost. They are lists under headings, which a message box would show as one block of text.
/// </summary>
internal sealed class FindingsDialogViewModel : ReactiveObject
{
    private readonly List<FindingsSection> _sections = [];

    /// <param name="title">For the title bar.</param>
    /// <param name="actionText">What the button does that agrees; null for a dialog that only tells and has OK.</param>
    public FindingsDialogViewModel(string title, string? actionText = null)
    {
        Title = title;
        IsQuestion = actionText != null;
        ActionText = actionText ?? Strings.OK;
        ConfirmCommand = ReactiveCommand.Create(() =>
        {
            Confirmed = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        });
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    public string Title { get; }

    /// <summary>Says what a question is about; the title bar is enough for the others.</summary>
    public string? Heading { get; init; }

    public string? Introduction { get; init; }

    public IReadOnlyList<FindingsSection> Sections => _sections;

    /// <summary>What to keep in mind, below the lists.</summary>
    public string? Note { get; init; }

    public bool IsQuestion { get; }

    public string ActionText { get; }

    /// <summary>The user pressed the button, and didn't cancel or close the dialog.</summary>
    public bool Confirmed { get; private set; }

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    public event EventHandler? CloseRequested;

    /// <summary>Adds a list; nothing when it has no <paramref name="lines"/>.</summary>
    internal void Add(string heading, IReadOnlyList<string> lines)
    {
        if (lines.Count > 0)
            _sections.Add(new FindingsSection(heading, lines));
    }
}
