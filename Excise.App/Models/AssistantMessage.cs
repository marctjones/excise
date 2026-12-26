using Excise.App.ViewModels;
using Excise.Core.Primitives;
using ReactiveUI;

namespace Excise.App.Models;

/// <summary>One question or answer in the Assistant pane. An answer grows while it is written.</summary>
internal sealed class AssistantMessage(bool isQuestion, string text = "") : ViewModelBase
{
    private string _text = UnicodeTextSafety.EscapeForDisplay(text);
    private string? _note;
    private string? _error;

    public bool IsQuestion { get; } = isQuestion;

    public string Author => IsQuestion ? "You" : "Assistant";

    /// <summary>The text with hidden direction controls spelled out: it may repeat the document's (#1205).</summary>
    public string Text
    {
        get => _text;
        set
        {
            this.RaiseAndSetIfChanged(ref _text, UnicodeTextSafety.EscapeForDisplay(value));
            this.RaisePropertyChanged(nameof(HasText));
        }
    }

    public bool HasText => Text.Length > 0;

    /// <summary>What the reader should know about the answer, or null.</summary>
    public string? Note
    {
        get => _note;
        set => this.RaiseAndSetIfChanged(ref _note, value);
    }

    /// <summary>Why there is no answer, or null.</summary>
    public string? Error
    {
        get => _error;
        set => this.RaiseAndSetIfChanged(ref _error, value);
    }
}
