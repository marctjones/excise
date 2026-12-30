using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Excise.App.Controls;
using Excise.App.Services.Host;
using Excise.Core.Xfa;
using Microsoft.Extensions.Logging;
using System.Threading.Tasks;

namespace Excise.App.Services;

internal sealed class AvaloniaUserDialogService : IUserDialogService
{
    private readonly ILogger<AvaloniaUserDialogService> _logger;
    private readonly IWindowHost? _windowHost;

    public AvaloniaUserDialogService(ILogger<AvaloniaUserDialogService> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// #1551: a document session's dialogs are owned by that session's window,
    /// as <paramref name="windowHost"/> resolves it. With no host, or no window
    /// yet, the desktop main window is the owner, as before.
    /// </summary>
    internal AvaloniaUserDialogService(ILogger<AvaloniaUserDialogService> logger, IWindowHost? windowHost)
        : this(logger)
    {
        _windowHost = windowHost;
    }

    public async Task ShowMessageAsync(string title, string message)
    {
        var surface = GetSurface();
        if (surface == null)
        {
            _logger.LogWarning("Could not show message dialog: Main window not found. Message was: {Message}", message);
            return;
        }

        var messageText = Body(message);
        AutomationProperties.SetName(messageText, title);
        AutomationProperties.SetHelpText(messageText, message);

        var okButton = FooterButton(Strings.OK, title, Strings.CloseThisMessage, DialogButtonRole.Primary, isDefault: true);
        okButton.IsCancel = true;

        var dialog = CreateDialog(surface, title, messageText, null, okButton);
        okButton.Click += (_, _) => dialog.Close();

        await dialog.ShowAsync<object?>();
    }

    public async Task<string?> PromptTextAsync(string title, string message, string? defaultValue = null)
    {
        var surface = GetSurface();
        if (surface == null)
        {
            _logger.LogWarning("Could not show text prompt: Main window not found. Prompt was: {Message}", message);
            return defaultValue;
        }

        // Multi-line: callers ask for sticky-note and text-box contents here.
        var textBox = new TextBox
        {
            Text = defaultValue ?? string.Empty,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 72,
        };
        AutomationProperties.SetName(textBox, title);
        AutomationProperties.SetHelpText(textBox, message);

        var okButton = FooterButton(Strings.OK, title, Strings.AcceptTheEnteredValue, DialogButtonRole.Primary, isDefault: true);
        var cancelButton = FooterButton(Strings.Cancel, title, Strings.CloseThisPromptWithoutApplyingA, DialogButtonRole.Cancel, isDefault: false);

        // The input sits below the scrolling message: a long prompt scrolls, the
        // field the user has to type in never scrolls away (#1622).
        var dialog = CreateDialog(surface, title, Body(message), textBox, okButton, cancelButton);
        okButton.Click += (_, _) => dialog.Close(textBox.Text);
        cancelButton.Click += (_, _) => dialog.Close(null);
        dialog.Opened += (_, _) =>
        {
            textBox.Focus();
            textBox.SelectAll();
        };

        return await dialog.ShowAsync<string?>();
    }

    public async Task<string?> PromptPasswordAsync(string title, string message)
    {
        var surface = GetSurface();
        if (surface == null)
        {
            _logger.LogWarning("Could not show password prompt: Main window not found. Prompt was: {Message}", message);
            return null;
        }

        var passwordBox = new TextBox { PasswordChar = '\u2022' };
        AutomationProperties.SetName(passwordBox, title);
        AutomationProperties.SetHelpText(passwordBox, message);

        var okButton = FooterButton(Strings.OK, title, Strings.AcceptTheEnteredPassword, DialogButtonRole.Primary, isDefault: true);
        var cancelButton = FooterButton(Strings.Cancel, title, Strings.CloseThisPasswordPromptWithoutApplying, DialogButtonRole.Cancel, isDefault: false);

        var dialog = CreateDialog(surface, title, Body(message), passwordBox, okButton, cancelButton);
        okButton.Click += (_, _) => dialog.Close(passwordBox.Text ?? string.Empty);
        cancelButton.Click += (_, _) => dialog.Close(null);
        dialog.Opened += (_, _) => passwordBox.Focus();

        return await dialog.ShowAsync<string?>();
    }

    /// <summary>
    /// Yes/No confirmation for a consequential action. Unlike
    /// <see cref="PromptTextAsync"/>/<see cref="PromptPasswordAsync"/> (where
    /// the affirmative button is the default), the Cancel button here is both
    /// <c>IsDefault</c> and <c>IsCancel</c> — the caller decides whether the
    /// action is destructive enough that Enter should not trigger it. Safe to
    /// reuse for any confirm dialog with that property. Cancel therefore carries
    /// the default-button emphasis, as a native destructive alert does.
    /// </summary>
    public Task<bool> ShowConfirmAsync(string title, string message) =>
        ConfirmAsync(title, message, Strings.Continue, enterConfirms: false);

    /// <summary>The same for something that destroys nothing: Enter presses <paramref name="actionText"/>.</summary>
    public Task<bool> ShowConfirmAsync(string title, string message, string actionText) =>
        ConfirmAsync(title, message, actionText, enterConfirms: true);

    private async Task<bool> ConfirmAsync(string title, string message, string actionText, bool enterConfirms)
    {
        var surface = GetSurface();
        if (surface == null)
        {
            _logger.LogWarning("Could not show confirm dialog: Main window not found. Message was: {Message}", message);
            return false;
        }

        var messageText = Body(message);
        AutomationProperties.SetName(messageText, title);
        AutomationProperties.SetHelpText(messageText, message);

        var continueButton = FooterButton(actionText, title, Strings.ProceedWithThisAction, DialogButtonRole.Primary, isDefault: enterConfirms);
        var cancelButton = FooterButton(Strings.Cancel, title, Strings.DoNotProceedWithThisAction, DialogButtonRole.Cancel, isDefault: !enterConfirms);
        cancelButton.IsCancel = true;

        var dialog = CreateDialog(surface, title, messageText, null, continueButton, cancelButton);
        continueButton.Click += (_, _) => dialog.Close(true);
        cancelButton.Click += (_, _) => dialog.Close(false);

        return await dialog.ShowAsync<bool>();
    }

    /// <summary>
    /// A choice among a few options, shown as radio buttons with the action and Cancel in a
    /// platform-ordered footer (#2410). Enter takes the action with the highlighted option;
    /// Escape or closing the window cancels.
    /// </summary>
    public async Task<int?> ChooseAsync(
        string title, string message, System.Collections.Generic.IReadOnlyList<string> options,
        int defaultIndex, string actionText)
    {
        ArgumentNullException.ThrowIfNull(options);
        var surface = GetSurface();
        if (surface == null)
        {
            _logger.LogWarning("Could not show choice dialog: Main window not found. Message was: {Message}", message);
            return null;
        }

        var choices = new StackPanel { Spacing = 4 };
        var group = $"choice-{Guid.NewGuid():N}";
        var radios = new System.Collections.Generic.List<RadioButton>();
        for (var i = 0; i < options.Count; i++)
        {
            var radio = new RadioButton { Content = options[i], GroupName = group, IsChecked = i == defaultIndex };
            AutomationProperties.SetName(radio, options[i]);
            radios.Add(radio);
            choices.Children.Add(radio);
        }

        var messageText = Body(message);
        AutomationProperties.SetName(messageText, title);

        var actionButton = FooterButton(actionText, title, null, DialogButtonRole.Primary, isDefault: true);
        var cancelButton = FooterButton(Strings.Cancel, title, null, DialogButtonRole.Cancel, isDefault: false);

        var dialog = CreateDialog(
            surface, title, new StackPanel { Spacing = 8, Children = { messageText, choices } }, null, actionButton, cancelButton);
        actionButton.Click += (_, _) =>
            dialog.Close(radios.FindIndex(r => r.IsChecked == true) is var chosen and >= 0 ? chosen : (int?)null);
        cancelButton.Click += (_, _) => dialog.Close(null);
        dialog.Opened += (_, _) =>
        {
            if (defaultIndex >= 0 && defaultIndex < radios.Count)
                radios[defaultIndex].Focus();
        };

        return await dialog.ShowAsync<int?>();
    }

    /// <summary>A question of the form's own. Escape, or closing the dialog, agrees to nothing.</summary>
    public async Task<int> AskForFormAsync(string title, string message, XfaQuestionButtons buttons)
    {
        var refusal = new XfaQuestion(message, buttons).Refusal;
        var surface = GetSurface();
        if (surface == null)
        {
            _logger.LogWarning("Could not show a form's question: Main window not found.");
            return refusal;
        }

        var messageText = Body(message);
        AutomationProperties.SetName(messageText, title);
        AutomationProperties.SetHelpText(messageText, message);

        (string Text, int Answer)[] choices = buttons switch
        {
            XfaQuestionButtons.OkCancel => [(Strings.OK, XfaQuestion.Ok), (Strings.Cancel, XfaQuestion.Cancel)],
            XfaQuestionButtons.YesNo => [(Strings.Yes, XfaQuestion.Yes), (Strings.No, XfaQuestion.No)],
            _ => [(Strings.Yes, XfaQuestion.Yes), (Strings.No, XfaQuestion.No), (Strings.Cancel, XfaQuestion.Cancel)],
        };
        var footer = new Button[choices.Length];
        for (var i = 0; i < choices.Length; i++)
        {
            var refuses = choices[i].Answer == refusal;
            footer[i] = FooterButton(choices[i].Text, title, null,
                i == 0 ? DialogButtonRole.Primary : refuses ? DialogButtonRole.Cancel : DialogButtonRole.Extra, isDefault: i == 0);
            footer[i].IsCancel = refuses;
        }
        var dialog = CreateDialog(surface, title, messageText, null, footer);
        foreach (var (button, choice) in System.Linq.Enumerable.Zip(footer, choices))
            button.Click += (_, _) => dialog.Close(choice.Answer);

        return await dialog.ShowAsync<int?>() ?? refusal;
    }

    /// <summary>
    /// Three-way Save / Don't Save / Cancel prompt for unsaved document changes
    /// (#1233).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Button roles are chosen so that neither of the two keys a user hits
    /// reflexively can destroy work:
    /// </para>
    /// <list type="bullet">
    /// <item><description><b>Enter</b> (<c>IsDefault</c>) is the SAVE button.</description></item>
    /// <item><description><b>Escape</b> (<c>IsCancel</c>) is Cancel, and
    /// closing the dialog by any other means also yields
    /// <see cref="UnsavedChangesDecision.Cancel"/> via the
    /// <c>ShowDialog</c> default.</description></item>
    /// <item><description><b>Don't Save</b> is neither, so it takes a deliberate
    /// click. It is the footer's Extra button: on macOS and Linux it stands apart
    /// at the left edge, on Windows it sits between Save and Cancel, as the
    /// platforms' own save prompts place it.</description></item>
    /// </list>
    /// <para>
    /// This inverts <see cref="ShowConfirmAsync"/>'s "Cancel is IsDefault"
    /// choice on purpose: there, Enter would perform a destructive action;
    /// here, Enter performs the SAFE one.
    /// </para>
    /// </remarks>
    public async Task<UnsavedChangesDecision> ShowUnsavedChangesAsync(
        string title, string message, string saveActionText)
    {
        var surface = GetSurface();
        if (surface == null)
        {
            // Fail-closed toward keeping the document: never report "discard"
            // just because there was nobody to ask.
            _logger.LogWarning(
                "Could not show unsaved-changes dialog: Main window not found. Message was: {Message}",
                message);
            return UnsavedChangesDecision.Cancel;
        }

        var messageText = Body(message);
        AutomationProperties.SetName(messageText, title);
        AutomationProperties.SetHelpText(messageText, message);

        var saveButton = FooterButton(
            string.IsNullOrWhiteSpace(saveActionText) ? Strings.Save : saveActionText, title,
            Strings.SaveTheChangesThenContinue,
            DialogButtonRole.Primary, isDefault: true);
        var discardButton = FooterButton(
            Strings.DontSave, title, Strings.ContinueAndPermanentlyLoseTheUnsaved,
            DialogButtonRole.Extra, isDefault: false);
        var cancelButton = FooterButton(
            Strings.Cancel, title, Strings.KeepTheDocumentOpenWithIts,
            DialogButtonRole.Cancel, isDefault: false);
        cancelButton.IsCancel = true;

        var dialog = CreateDialog(surface, title, messageText, null, saveButton, discardButton, cancelButton);
        dialog.Width = 480;
        saveButton.Click += (_, _) => dialog.Close(UnsavedChangesDecision.Save);
        discardButton.Click += (_, _) => dialog.Close(UnsavedChangesDecision.Discard);
        cancelButton.Click += (_, _) => dialog.Close(UnsavedChangesDecision.Cancel);

        return await dialog.ShowAsync<UnsavedChangesDecision>();
    }

    /// <summary>
    /// Replace Original / Save a Copy / Don't Save / Cancel, when closing would lose edits to an
    /// opened file (#2614). Enter saves a copy and Escape cancels: neither replaces the original.
    /// </summary>
    public async Task<UnsavedChangesDecision> AskToSaveOriginalAsync(string title, string message)
    {
        var surface = GetSurface();
        if (surface == null)
        {
            _logger.LogWarning("Could not show save-original dialog: Main window not found. Message was: {Message}", message);
            return UnsavedChangesDecision.Cancel;
        }

        var messageText = Body(message);
        AutomationProperties.SetName(messageText, title);
        AutomationProperties.SetHelpText(messageText, message);

        var replaceButton = FooterButton(
            Strings.ReplaceOriginal, title, Strings.SaveTheChangesOverTheFile,
            DialogButtonRole.Primary, isDefault: false);
        var copyButton = FooterButton(
            Strings.SaveACopy, title, Strings.ChooseANewFileForThe,
            DialogButtonRole.Primary, isDefault: true);
        var discardButton = FooterButton(
            Strings.DontSave, title, Strings.ContinueAndPermanentlyLoseTheUnsaved,
            DialogButtonRole.Extra, isDefault: false);
        var cancelButton = FooterButton(
            Strings.Cancel, title, Strings.KeepTheDocumentOpenWithIts,
            DialogButtonRole.Cancel, isDefault: false);
        cancelButton.IsCancel = true;

        var dialog = CreateDialog(surface, title, messageText, null, replaceButton, copyButton, discardButton, cancelButton);
        dialog.Width = 580;
        replaceButton.Click += (_, _) => dialog.Close(UnsavedChangesDecision.ReplaceOriginal);
        copyButton.Click += (_, _) => dialog.Close(UnsavedChangesDecision.SaveCopy);
        discardButton.Click += (_, _) => dialog.Close(UnsavedChangesDecision.Discard);
        cancelButton.Click += (_, _) => dialog.Close(UnsavedChangesDecision.Cancel);

        return await dialog.ShowAsync<UnsavedChangesDecision>();
    }

    /// <summary>
    /// Replace / Save a Copy / Cancel before the first Save over an opened file (#2599). Enter
    /// saves a copy, which loses nothing (#2617), and Escape cancels.
    /// </summary>
    public async Task<SaveOverOriginalDecision> AskToReplaceOriginalAsync(string title, string message)
    {
        var surface = GetSurface();
        if (surface == null)
        {
            _logger.LogWarning("Could not show replace-original dialog: Main window not found. Message was: {Message}", message);
            return SaveOverOriginalDecision.Cancel;
        }

        var messageText = Body(message);
        AutomationProperties.SetName(messageText, title);
        AutomationProperties.SetHelpText(messageText, message);

        var replaceButton = FooterButton(
            Strings.Replace, title, Strings.SaveTheChangesOverTheFileYouOpened,
            DialogButtonRole.Primary, isDefault: false);
        var copyButton = FooterButton(
            Strings.SaveACopy, title, Strings.ChooseANewFileForTheChangesAnd,
            DialogButtonRole.Primary, isDefault: true);
        var cancelButton = FooterButton(
            Strings.Cancel, title, Strings.DoNotSave, DialogButtonRole.Cancel, isDefault: false);
        cancelButton.IsCancel = true;

        var dialog = CreateDialog(surface, title, messageText, null, replaceButton, copyButton, cancelButton);
        dialog.Width = 480;
        replaceButton.Click += (_, _) => dialog.Close(SaveOverOriginalDecision.Replace);
        copyButton.Click += (_, _) => dialog.Close(SaveOverOriginalDecision.SaveCopy);
        cancelButton.Click += (_, _) => dialog.Close(SaveOverOriginalDecision.Cancel);

        return await dialog.ShowAsync<SaveOverOriginalDecision>();
    }

    /// <summary>
    /// Redact / Keep / Cancel for marked areas going into a new file (#2561). Enter redacts, Escape
    /// cancels, and keeping the marked content takes a deliberate click.
    /// </summary>
    public async Task<MarkedAreasDecision> AskAboutMarkedAreasAsync(string title, string message)
    {
        var surface = GetSurface();
        if (surface == null)
        {
            _logger.LogWarning("Could not show marked-areas dialog: Main window not found. Message was: {Message}", message);
            return MarkedAreasDecision.Cancel;
        }

        var messageText = Body(message);
        AutomationProperties.SetName(messageText, title);
        AutomationProperties.SetHelpText(messageText, message);

        var redactButton = FooterButton(
            Strings.RedactInTheNewFile, title, Strings.RemoveTheMarkedContentFromThe,
            DialogButtonRole.Primary, isDefault: true);
        var keepButton = FooterButton(
            Strings.KeepMarkedContent, title, Strings.WriteTheNewFileWithThe,
            DialogButtonRole.Extra, isDefault: false);
        var cancelButton = FooterButton(
            Strings.Cancel, title, Strings.DoNotWriteANewFile, DialogButtonRole.Cancel, isDefault: false);
        cancelButton.IsCancel = true;

        var dialog = CreateDialog(surface, title, messageText, null, redactButton, keepButton, cancelButton);
        dialog.Width = 520;
        redactButton.Click += (_, _) => dialog.Close(MarkedAreasDecision.Redact);
        keepButton.Click += (_, _) => dialog.Close(MarkedAreasDecision.Keep);
        cancelButton.Click += (_, _) => dialog.Close(MarkedAreasDecision.Cancel);

        return await dialog.ShowAsync<MarkedAreasDecision>();
    }

    /// <summary>Apply Redactions / Save Anyway / Cancel (#2617). Enter applies them; Escape cancels.</summary>
    public async Task<MarkedAreasDecision> AskToSaveMarkedAreasAsync(string title, string message)
    {
        var surface = GetSurface();
        if (surface == null)
        {
            _logger.LogWarning("Could not show save-marked-areas dialog: Main window not found. Message was: {Message}", message);
            return MarkedAreasDecision.Cancel;
        }

        var messageText = Body(message);
        AutomationProperties.SetName(messageText, title);
        AutomationProperties.SetHelpText(messageText, message);

        var applyButton = ApplyRedactionsButton(title);
        var keepButton = SaveAnywayButton(title);
        var cancelButton = FooterButton(
            Strings.Cancel, title, Strings.DoNotSave, DialogButtonRole.Cancel, isDefault: false);
        cancelButton.IsCancel = true;

        var dialog = CreateDialog(surface, title, messageText, null, applyButton, keepButton, cancelButton);
        dialog.Width = 520;
        applyButton.Click += (_, _) => dialog.Close(MarkedAreasDecision.Redact);
        keepButton.Click += (_, _) => dialog.Close(MarkedAreasDecision.Keep);
        cancelButton.Click += (_, _) => dialog.Close(MarkedAreasDecision.Cancel);

        return await dialog.ShowAsync<MarkedAreasDecision>();
    }

    /// <summary>Apply Redactions / Save Anyway / Don't Save / Cancel, when closing (#2617).</summary>
    public async Task<UnsavedChangesDecision> AskToSaveMarkedOnCloseAsync(string title, string message)
    {
        var surface = GetSurface();
        if (surface == null)
        {
            _logger.LogWarning("Could not show save-marked-on-close dialog: Main window not found. Message was: {Message}", message);
            return UnsavedChangesDecision.Cancel;
        }

        var messageText = Body(message);
        AutomationProperties.SetName(messageText, title);
        AutomationProperties.SetHelpText(messageText, message);

        var applyButton = ApplyRedactionsButton(title);
        var keepButton = SaveAnywayButton(title);
        var discardButton = FooterButton(
            Strings.DontSave, title, Strings.ContinueAndPermanentlyLoseTheUnsaved,
            DialogButtonRole.Extra, isDefault: false);
        var cancelButton = FooterButton(
            Strings.Cancel, title, Strings.KeepTheDocumentOpenWithIts,
            DialogButtonRole.Cancel, isDefault: false);
        cancelButton.IsCancel = true;

        var dialog = CreateDialog(surface, title, messageText, null, applyButton, keepButton, discardButton, cancelButton);
        dialog.Width = 580;
        applyButton.Click += (_, _) => dialog.Close(UnsavedChangesDecision.ApplyRedactions);
        keepButton.Click += (_, _) => dialog.Close(UnsavedChangesDecision.SaveWithMarks);
        discardButton.Click += (_, _) => dialog.Close(UnsavedChangesDecision.Discard);
        cancelButton.Click += (_, _) => dialog.Close(UnsavedChangesDecision.Cancel);

        return await dialog.ShowAsync<UnsavedChangesDecision>();
    }

    private static Button ApplyRedactionsButton(string title) => FooterButton(
        Strings.ApplyRedactions2, title, Strings.RemoveTheMarkedContentAndSave,
        DialogButtonRole.Primary, isDefault: true);

    private static Button SaveAnywayButton(string title) => FooterButton(
        Strings.SaveAnyway, title, Strings.SaveTheFileWithTheMarked,
        DialogButtonRole.Extra, isDefault: false);

    /// <summary>Message body text: wraps, and is selectable so a long report can be copied.</summary>
    private static SelectableTextBlock Body(string message) => new()
    {
        Text = message,
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>
    /// A footer button in the shared dialog look (<c>Styles/Controls.axaml</c>
    /// <c>dialog-button</c>); the default button carries the accent, so Enter's
    /// target is visible, as on every platform's own alerts.
    /// </summary>
    private static Button FooterButton(string text, string title, string? help, DialogButtonRole role, bool isDefault)
    {
        var button = new Button { Content = text, IsDefault = isDefault };
        button.Classes.Add("dialog-button");
        if (isDefault)
            button.Classes.Add("accent");
        DialogButtonPanel.SetRole(button, role);
        AutomationProperties.SetName(button, $"{text} - {title}");
        if (help != null)
            AutomationProperties.SetHelpText(button, help);
        return button;
    }

    /// <summary>
    /// The one layout every message, prompt and confirmation shares with the
    /// XAML dialogs: the message, an optional input, and a platform-ordered
    /// footer (#1999) styled by <c>Border.dialog-footer</c>. The title is in the
    /// title bar only, not repeated as a heading (#2481).
    /// </summary>
    /// <remarks>
    /// <para>#1622: a LONG message cannot push the buttons off the bottom of the
    /// window. The grid is <c>*,Auto,Auto</c>, so the input and footer rows are
    /// measured FIRST and the scrolling message gets only what is left, and the
    /// window sizes to its content up to a limit. A
    /// StackPanel would give the message unbounded height and the buttons would
    /// go off-screen with it, as the #1586 redaction report once did.</para>
    /// <para>The dialog is as tall as its content: a one-line message opens as a
    /// compact alert, as native ones do, instead of a fixed-height window with
    /// empty space above its buttons.</para>
    /// </remarks>
    private static IShownDialog CreateDialog(
        IDialogSurface surface, string title, Control message, Control? input, params Button[] buttons)
    {
        var scroller = new ScrollViewer
        {
            Content = message,
            HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };

        var footerPanel = new DialogButtonPanel();
        foreach (var button in buttons)
            footerPanel.Children.Add(button);
        var footer = new Border { Child = footerPanel };
        footer.Classes.Add("dialog-footer");

        var body = new Grid
        {
            // A one-line alert keeps some room above its buttons.
            MinHeight = 48,
            RowDefinitions = new RowDefinitions("*,Auto"),
        };
        body.Classes.Add("dialog-body");
        Grid.SetRow(scroller, 0);
        body.Children.Add(scroller);
        if (input != null)
        {
            body.RowSpacing = 12;
            Grid.SetRow(input, 1);
            body.Children.Add(input);
        }

        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(footer, 1);
        grid.Children.Add(body);
        grid.Children.Add(footer);
        return surface.CreateDialog(title, grid);
    }

    private IDialogSurface? GetSurface()
    {
        if (_windowHost?.DialogSurface is { } surface)
            return surface;

        return Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window }
            ? new WindowDialogSurface(window)
            : null;
    }
}
