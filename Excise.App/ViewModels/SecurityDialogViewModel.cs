using Excise.App.Services;
using Excise.Objects.Encryption;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Reactive;
using System.Reactive.Subjects;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// ViewModel for the "Document &gt; Security..." dialog (#641): set, change,
/// or remove password protection on the currently-open document. State is
/// owned here, the actual crypto/IO driven through injected delegates so this class is
/// unit-testable without a real window, storage provider, or PDF — see
/// <c>MainWindowViewModel.Security.cs</c> for the delegates that wire this
/// up to <see cref="Excise.Core.Writing.PdfDocumentWriter"/>.
///
/// Two distinct commands, deliberately not one "Apply" that infers intent
/// from blank fields: <see cref="ApplyCommand"/> always writes an encrypted
/// copy (AES-256, with whatever passwords are set, including blank
/// passwords — a valid "encrypted, no open prompt" configuration), and
/// <see cref="RemoveProtectionCommand"/> is the only path that writes an
/// unprotected copy. Clearing the password fields and clicking Apply on an
/// already-encrypted document must NOT silently strip protection — that is
/// exactly the #638 failure mode ("saving an encrypted source drops
/// encryption without asking") re-created on this new surface, and the
/// reason these are two separate, separately-gated commands rather than one
/// that guesses from field state.
///
/// #2086 adds the permission checkboxes and the owner-only route. The boxes start at the
/// document's own <c>/P</c>; Apply writes exactly that mask unless a box was changed, so a
/// restriction is only granted or added deliberately. On an encrypted document with no open
/// password (only an owner password, or none) there is no password to check, so the footer's
/// extra button becomes Remove Restrictions… instead of a Remove Protection that a blank
/// "current password" would satisfy (#1548's accidental path 1).
/// </summary>
internal sealed class SecurityDialogViewModel : FieldValidatingViewModel, IDisposable
{
    private readonly Func<string?, bool> _verifyCurrentPassword;
    private readonly Func<string?, string?, int, Task<string?>> _applyAsync;
    private readonly Func<Task<string?>> _removeProtectionAsync;
    private readonly Func<Task<string?>>? _removeRestrictionsAsync;
    private readonly PdfPermissions _documentPermissions;
    private readonly PermissionChoices _seedChoices;
    private readonly BehaviorSubject<bool> _canApply;
    private readonly BehaviorSubject<bool> _canRemove;

    /// <summary>Whether the document was already encrypted when this dialog was opened.</summary>
    public bool IsEncrypted { get; }

    /// <summary>
    /// Whether the open document needs a password to open (a non-empty user password). False for an
    /// unencrypted document and for one protected only by an owner password.
    /// </summary>
    public bool HasOpenPassword { get; }

    /// <summary>The Current password field: only an encrypted document with an open password has one to check.</summary>
    public bool ShowCurrentPassword => IsEncrypted && HasOpenPassword;

    /// <summary>
    /// True on an encrypted document with no open password (#2086): the footer's extra button runs
    /// Remove Restrictions…, which needs no password, rather than Remove Protection.
    /// </summary>
    public bool RemoveRoutesToRestrictions => IsEncrypted && !HasOpenPassword && _removeRestrictionsAsync != null;

    /// <summary>The footer's extra button.</summary>
    public string RemoveButtonText => RemoveRoutesToRestrictions ? Strings.RemoveRestrictions : Strings.RemoveProtection;

    /// <summary>The extra button's accessible name, which tests and screen readers find it by.</summary>
    public string RemoveButtonAutomationName => RemoveRoutesToRestrictions ? Strings.RemoveRestrictions2 : Strings.RemovePasswordProtection;

    /// <summary>What the document restricts, as one sentence for the dialog; null when it restricts nothing.</summary>
    public string? RestrictionSummary
    {
        get
        {
            var denied = DocumentRestrictions.Denied(_documentPermissions);
            return denied.Count == 0 ? null : UiText.Format(Strings.ThisDocumentRestricts, DocumentRestrictions.Describe(denied));
        }
    }

    private string _currentPassword = string.Empty;
    /// <summary>Only meaningful (and only shown) when <see cref="IsEncrypted"/> is true.</summary>
    public string CurrentPassword
    {
        get => _currentPassword;
        set
        {
            this.RaiseAndSetIfChanged(ref _currentPassword, value);
            SetFieldError(nameof(CurrentPassword), null);
        }
    }

    private string _newUserPassword = string.Empty;
    public string NewUserPassword
    {
        get => _newUserPassword;
        set
        {
            this.RaiseAndSetIfChanged(ref _newUserPassword, value);
            this.RaisePropertyChanged(nameof(PasswordMismatchMessage));
            // #2475: the mismatch is shown on the confirmation field, and announced with it.
            SetFieldError(nameof(ConfirmNewUserPassword), PasswordMismatchMessage);
            SetFieldError(nameof(NewOwnerPassword), OwnerPasswordMessage);
            UpdateCanExecute();
        }
    }

    private string _confirmNewUserPassword = string.Empty;
    /// <summary>
    /// The new open password typed a second time (#2001). A typo in a password
    /// that is required to open the copy locks the user out of it, so Apply
    /// waits until both entries match.
    /// </summary>
    public string ConfirmNewUserPassword
    {
        get => _confirmNewUserPassword;
        set
        {
            this.RaiseAndSetIfChanged(ref _confirmNewUserPassword, value);
            this.RaisePropertyChanged(nameof(PasswordMismatchMessage));
            // #2475: the mismatch is shown on the confirmation field, and announced with it.
            SetFieldError(nameof(ConfirmNewUserPassword), PasswordMismatchMessage);
            UpdateCanExecute();
        }
    }

    /// <summary>True when the confirmation equals the new open password (both empty counts).</summary>
    public bool UserPasswordsMatch => string.Equals(NewUserPassword, ConfirmNewUserPassword, StringComparison.Ordinal);

    /// <summary>Shown once the confirmation has been typed and differs; null otherwise.</summary>
    public string? PasswordMismatchMessage =>
        !string.IsNullOrEmpty(ConfirmNewUserPassword) && !UserPasswordsMatch
            ? Strings.TheTwoPasswordsToOpenDo
            : null;

    private bool _revealPasswords;
    /// <summary>Show password characters instead of bullets (#2001).</summary>
    public bool RevealPasswords
    {
        get => _revealPasswords;
        set
        {
            this.RaiseAndSetIfChanged(ref _revealPasswords, value);
            this.RaisePropertyChanged(nameof(PasswordMaskChar));
        }
    }

    /// <summary>The TextBox mask: a bullet, or none while <see cref="RevealPasswords"/> is on.</summary>
    public char PasswordMaskChar => RevealPasswords ? '\0' : '•';

    private string _newOwnerPassword = string.Empty;
    public string NewOwnerPassword
    {
        get => _newOwnerPassword;
        set
        {
            this.RaiseAndSetIfChanged(ref _newOwnerPassword, value);
            SetFieldError(nameof(NewOwnerPassword), OwnerPasswordMessage);
            UpdateCanExecute();
        }
    }

    /// <summary>
    /// What is wrong with the password to change permissions, or null. A copy that restricts anything needs
    /// one of its own: without it the password to open lifts the restrictions too, and with neither anyone
    /// can. Untouched permissions with no new password are not asked about, because Apply then keeps the
    /// document's restrictions as they are.
    /// </summary>
    public string? OwnerPasswordMessage
    {
        get
        {
            if (CurrentChoices == PermissionChoices.AllAllowed || !(PermissionsChanged || HasAnyNewPassword))
                return null;
            if (string.IsNullOrEmpty(NewOwnerPassword))
                return Strings.RestrictionsNeedAPasswordToChange;
            return NewOwnerPassword == NewUserPassword ? Strings.ThePasswordToChangePermissionsMustDiffer : null;
        }
    }

    private bool _allowPrint;
    /// <summary>/P bit 3. The other boxes below map to one Table 22 bit each, as named.</summary>
    public bool AllowPrint
    {
        get => _allowPrint;
        set { this.RaiseAndSetIfChanged(ref _allowPrint, value); OnPermissionChoiceChanged(); }
    }

    private bool _allowPrintHighQuality;
    /// <summary>/P bit 12. Only meaningful while <see cref="AllowPrint"/> is on.</summary>
    public bool AllowPrintHighQuality
    {
        get => _allowPrintHighQuality;
        set { this.RaiseAndSetIfChanged(ref _allowPrintHighQuality, value); OnPermissionChoiceChanged(); }
    }

    private bool _allowCopy;
    /// <summary>/P bit 5.</summary>
    public bool AllowCopy
    {
        get => _allowCopy;
        set { this.RaiseAndSetIfChanged(ref _allowCopy, value); OnPermissionChoiceChanged(); }
    }

    private bool _allowModify;
    /// <summary>/P bit 4.</summary>
    public bool AllowModify
    {
        get => _allowModify;
        set { this.RaiseAndSetIfChanged(ref _allowModify, value); OnPermissionChoiceChanged(); }
    }

    private bool _allowAnnotate;
    /// <summary>/P bit 6, which also allows filling in forms.</summary>
    public bool AllowAnnotate
    {
        get => _allowAnnotate;
        set { this.RaiseAndSetIfChanged(ref _allowAnnotate, value); OnPermissionChoiceChanged(); }
    }

    private bool _allowFillForms;
    /// <summary>/P bit 9.</summary>
    public bool AllowFillForms
    {
        get => _allowFillForms;
        set { this.RaiseAndSetIfChanged(ref _allowFillForms, value); OnPermissionChoiceChanged(); }
    }

    private bool _allowAssemble;
    /// <summary>/P bit 11.</summary>
    public bool AllowAssemble
    {
        get => _allowAssemble;
        set { this.RaiseAndSetIfChanged(ref _allowAssemble, value); OnPermissionChoiceChanged(); }
    }

    private PermissionChoices CurrentChoices => new(
        AllowPrint, AllowPrintHighQuality, AllowCopy, AllowModify, AllowAnnotate, AllowFillForms, AllowAssemble);

    /// <summary>Whether any permission box differs from the document's own <c>/P</c>.</summary>
    public bool PermissionsChanged => CurrentChoices != _seedChoices;

    /// <summary>
    /// The <c>/P</c> Apply writes: the document's own value, bit for bit, until a box is changed
    /// (#1548: Apply keeps the restrictions it was not asked to change), then the boxes' mask.
    /// </summary>
    public int SelectedPermissions => PermissionsChanged ? CurrentChoices.ToRawValue() : _documentPermissions.RawValue;

    private void OnPermissionChoiceChanged()
    {
        this.RaisePropertyChanged(nameof(PermissionsChanged));
        SetFieldError(nameof(NewOwnerPassword), OwnerPasswordMessage);
        UpdateCanExecute();
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isBusy, value);
            this.RaisePropertyChanged(nameof(CanEditOptions));
            this.RaisePropertyChanged(nameof(CloseButtonText));
            UpdateCanExecute();
        }
    }

    private bool _isDone;
    public bool IsDone
    {
        get => _isDone;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isDone, value);
            this.RaisePropertyChanged(nameof(CanEditOptions));
            UpdateCanExecute();
        }
    }

    /// <summary>True while neither busy nor finished — fields are still editable.</summary>
    public bool CanEditOptions => !IsBusy && !IsDone;

    /// <summary>
    /// Whether at least one new password field has content. On a document
    /// that ISN'T currently encrypted, this must be true before Apply does
    /// anything — otherwise there is nothing to protect and Apply would be
    /// a confusing no-op button.
    /// </summary>
    private bool HasAnyNewPassword => !string.IsNullOrEmpty(NewUserPassword) || !string.IsNullOrEmpty(NewOwnerPassword);

    /// <summary>
    /// Explicit, bindable mirror of <see cref="ApplyCommand"/>'s canExecute
    /// state. Avalonia's <c>Button.IsEnabled</c> is not reliably driven by
    /// <c>ICommand.CanExecute</c> alone in this codebase's usage — every other
    /// gated command in the app binds <c>IsEnabled</c> directly (see e.g.
    /// <c>MainWindow.axaml</c>'s <c>IsDocumentLoaded</c> bindings) — so this
    /// follows the same convention rather than relying on implicit
    /// command-source wiring.
    /// </summary>
    public bool CanApply =>
        !IsBusy && !IsDone && (IsEncrypted || HasAnyNewPassword || PermissionsChanged) && UserPasswordsMatch
        && OwnerPasswordMessage is null;

    /// <summary>Only meaningful on an already-encrypted document — nothing to remove otherwise.</summary>
    public bool CanRemove => !IsBusy && !IsDone && IsEncrypted;

    public string CloseButtonText => IsBusy ? Strings.Working : Strings.Close;

    private string? _errorMessage;
    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _errorMessage, value);
            this.RaisePropertyChanged(nameof(FooterErrorMessage));
        }
    }

    /// <summary>
    /// What the footer bar shows: an error that belongs to no field (a failed save). An error on
    /// a field is drawn and announced on that field instead (#2475), so it is not said twice.
    /// </summary>
    public string? FooterErrorMessage => HasErrors ? null : ErrorMessage;

    /// <inheritdoc />
    protected override void OnFieldErrorsChanged() => this.RaisePropertyChanged(nameof(FooterErrorMessage));

    private string? _resultMessage;
    public string? ResultMessage
    {
        get => _resultMessage;
        private set => this.RaiseAndSetIfChanged(ref _resultMessage, value);
    }

    public ReactiveCommand<Unit, Unit> ApplyCommand { get; }

    public ReactiveCommand<Unit, Unit> RemoveProtectionCommand { get; }

    public ReactiveCommand<Unit, Unit> CloseCommand { get; }

    /// <summary>Raised when the dialog should close.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Raised once Apply or Remove finishes successfully, carrying the output file path.</summary>
    public event EventHandler<string>? Completed;

    /// <summary>
    /// A dialog for a document whose permissions are all allowed and that, when encrypted, has an
    /// open password: Apply's permissions are ignored and there is no Remove Restrictions route.
    /// </summary>
    public SecurityDialogViewModel(
        bool isEncrypted,
        Func<string?, bool> verifyCurrentPassword,
        Func<string?, string?, Task<string?>> applyAsync,
        Func<Task<string?>> removeProtectionAsync)
        : this(
            isEncrypted,
            hasOpenPassword: isEncrypted,
            PdfPermissions.AllAllowed,
            verifyCurrentPassword,
            applyAsync is null ? null! : (user, owner, _) => applyAsync(user, owner),
            removeProtectionAsync,
            removeRestrictionsAsync: null)
    {
    }

    /// <param name="isEncrypted">Whether the open document is encrypted.</param>
    /// <param name="hasOpenPassword">Whether it needs a non-empty user password to open.</param>
    /// <param name="documentPermissions">Its own <c>/P</c>, which seeds the permission boxes.</param>
    /// <param name="verifyCurrentPassword">Checks the Current password field against the open password.</param>
    /// <param name="applyAsync">Writes a protected copy: user password, owner password, <c>/P</c>.</param>
    /// <param name="removeProtectionAsync">Writes an unprotected copy.</param>
    /// <param name="removeRestrictionsAsync">Writes a copy with every permission allowed (#2086); null for none.</param>
    public SecurityDialogViewModel(
        bool isEncrypted,
        bool hasOpenPassword,
        PdfPermissions documentPermissions,
        Func<string?, bool> verifyCurrentPassword,
        Func<string?, string?, int, Task<string?>> applyAsync,
        Func<Task<string?>> removeProtectionAsync,
        Func<Task<string?>>? removeRestrictionsAsync)
    {
        IsEncrypted = isEncrypted;
        HasOpenPassword = isEncrypted && hasOpenPassword;
        _documentPermissions = documentPermissions;
        _seedChoices = PermissionChoices.From(documentPermissions);
        _allowPrint = _seedChoices.Print;
        _allowPrintHighQuality = _seedChoices.PrintHighQuality;
        _allowCopy = _seedChoices.Copy;
        _allowModify = _seedChoices.Modify;
        _allowAnnotate = _seedChoices.Annotate;
        _allowFillForms = _seedChoices.FillForms;
        _allowAssemble = _seedChoices.Assemble;
        _verifyCurrentPassword = verifyCurrentPassword ?? throw new ArgumentNullException(nameof(verifyCurrentPassword));
        _applyAsync = applyAsync ?? throw new ArgumentNullException(nameof(applyAsync));
        _removeProtectionAsync = removeProtectionAsync ?? throw new ArgumentNullException(nameof(removeProtectionAsync));
        _removeRestrictionsAsync = removeRestrictionsAsync;

        // BehaviorSubject driving canExecute, not ReactiveUI's WhenAnyValue —
        // the established workaround for IL2026/IL3050 trim/AOT-unsafe
        // expression-tree member chains.
        _canApply = new BehaviorSubject<bool>(CanApply);
        _canRemove = new BehaviorSubject<bool>(CanRemove);
        ApplyCommand = ReactiveCommand.CreateFromTask(ApplyCoreAsync, _canApply);
        RemoveProtectionCommand = ReactiveCommand.CreateFromTask(RemoveCoreAsync, _canRemove);
        CloseCommand = ReactiveCommand.Create(CloseOrIgnore);
    }

    private bool _disposed;

    /// <summary>
    /// Called by whoever shows the dialog once it has closed (#2165): completes and
    /// releases the two canExecute subjects.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _canApply.OnCompleted();
        _canApply.Dispose();
        _canRemove.OnCompleted();
        _canRemove.Dispose();
    }

    private void UpdateCanExecute()
    {
        if (_disposed)
            return;
        _canApply.OnNext(CanApply);
        _canRemove.OnNext(CanRemove);
        // The XAML binds IsEnabled to CanApply/CanRemove directly (see
        // CanApply for why), so the computed
        // properties must ALSO raise change notifications — the
        // BehaviorSubjects above only feed the ReactiveCommands. Missing
        // these raises left the Apply button permanently disabled in the
        // real window while every ViewModel-only test passed; caught by
        // SecurityDialogUiTests' real headless click.
        this.RaisePropertyChanged(nameof(CanApply));
        this.RaisePropertyChanged(nameof(CanRemove));
    }

    private async Task ApplyCoreAsync()
    {
        ErrorMessage = null;
        ResultMessage = null;

        if (IsEncrypted && !_verifyCurrentPassword(CurrentPassword))
        {
            SetFieldError(nameof(CurrentPassword), Strings.CurrentPasswordIsIncorrect);
            ErrorMessage = Strings.CurrentPasswordIsIncorrect;
            return;
        }

        // CanApply already requires this; checked again so no caller path can
        // encrypt with a password the user did not type twice.
        if (!UserPasswordsMatch)
        {
            SetFieldError(nameof(ConfirmNewUserPassword), Strings.TheTwoPasswordsToOpenDo);
            ErrorMessage = Strings.TheTwoPasswordsToOpenDo;
            return;
        }

        if (OwnerPasswordMessage is { } ownerPasswordProblem)
        {
            SetFieldError(nameof(NewOwnerPassword), ownerPasswordProblem);
            ErrorMessage = ownerPasswordProblem;
            return;
        }

        IsBusy = true;
        try
        {
            var outputPath = await _applyAsync(
                NullIfEmpty(NewUserPassword), NullIfEmpty(NewOwnerPassword), SelectedPermissions).ConfigureAwait(true);

            if (outputPath == null)
            {
                // User cancelled the save-target picker — not an error.
                return;
            }

            ResultMessage = UiText.Format(Strings.PasswordProtectionAppliedSavedTo, outputPath);
            IsDone = true;
            Completed?.Invoke(this, outputPath);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            ErrorMessage = UiText.Format(Strings.FailedToApplyPasswordProtection, ex.Message);
        }
#pragma warning restore CA1031
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RemoveCoreAsync()
    {
        ErrorMessage = null;
        ResultMessage = null;

        if (RemoveRoutesToRestrictions)
        {
            await RemoveRestrictionsCoreAsync().ConfigureAwait(true);
            return;
        }

        if (!_verifyCurrentPassword(CurrentPassword))
        {
            SetFieldError(nameof(CurrentPassword), Strings.CurrentPasswordIsIncorrect);
            ErrorMessage = Strings.CurrentPasswordIsIncorrect;
            return;
        }

        IsBusy = true;
        try
        {
            var outputPath = await _removeProtectionAsync().ConfigureAwait(true);

            if (outputPath == null)
            {
                // User cancelled the confirmation or the save-target picker.
                return;
            }

            ResultMessage = UiText.Format(Strings.PasswordProtectionRemovedSavedTo, outputPath);
            IsDone = true;
            Completed?.Invoke(this, outputPath);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            ErrorMessage = UiText.Format(Strings.FailedToRemovePasswordProtection, ex.Message);
        }
#pragma warning restore CA1031
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// The owner-only route (#2086): no password to check, so nothing is verified here. The delegate
    /// confirms with the user, naming what will no longer be enforced, before anything is written.
    /// </summary>
    private async Task RemoveRestrictionsCoreAsync()
    {
        IsBusy = true;
        try
        {
            var outputPath = await _removeRestrictionsAsync!().ConfigureAwait(true);
            if (outputPath == null)
                return;

            ResultMessage = UiText.Format(Strings.RestrictionsRemovedSavedTo, outputPath);
            IsDone = true;
            Completed?.Invoke(this, outputPath);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            ErrorMessage = UiText.Format(Strings.FailedToRemoveRestrictions, ex.Message);
        }
#pragma warning restore CA1031
        finally
        {
            IsBusy = false;
        }
    }

    private void CloseOrIgnore()
    {
        if (IsBusy) return;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;
}
