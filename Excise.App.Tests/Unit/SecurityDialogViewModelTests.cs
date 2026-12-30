using System;
using System.Reactive.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using AwesomeAssertions;
using Excise.Objects.Encryption;
using Excise.App.ViewModels;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// Wiring tests for the "Document &gt; Security..." dialog (#641): command
/// enablement, password verification gating, and — most importantly — that
/// Apply and Remove Protection are genuinely separate paths so blank
/// password fields can never silently strip encryption (the #638 failure
/// mode re-created on this surface). All against injected fake delegates,
/// so these run without a window, storage provider, or real crypto — the
/// actual encryption writer is covered by
/// <c>Excise.Core.Tests/Writing/PdfDocumentWriterEncryptionTests.cs</c> and
/// the qpdf/mutool/Ghostscript interop suite.
/// </summary>
public class SecurityDialogViewModelTests
{
    private static SecurityDialogViewModel Make(
        bool isEncrypted,
        Func<string?, bool>? verify = null,
        Func<string?, string?, Task<string?>>? apply = null,
        Func<Task<string?>>? remove = null)
        => new(
            isEncrypted,
            verify ?? (_ => true),
            apply ?? ((_, _) => Task.FromResult<string?>("/tmp/out.pdf")),
            remove ?? (() => Task.FromResult<string?>("/tmp/out.pdf")));

    [Fact]
    public void UnencryptedDocument_ApplyDisabledUntilAPasswordIsEntered()
    {
        var vm = Make(isEncrypted: false);

        vm.CanApply.Should().BeFalse("with no password entered there is nothing to protect");
        ((ICommand)vm.ApplyCommand).CanExecute(null).Should().BeFalse();

        vm.NewUserPassword = "secret";

        vm.ConfirmNewUserPassword = "secret";
        vm.CanApply.Should().BeTrue();
        ((ICommand)vm.ApplyCommand).CanExecute(null).Should().BeTrue();

        vm.NewUserPassword = "";
        vm.ConfirmNewUserPassword = "";
        vm.NewOwnerPassword = "owner-only";
        vm.CanApply.Should().BeTrue("an owner-only password is a valid configuration");
    }

    [Fact]
    public void UnencryptedDocument_RemoveProtectionIsNeverAvailable()
    {
        var vm = Make(isEncrypted: false);
        vm.CanRemove.Should().BeFalse("there is no protection to remove");
        ((ICommand)vm.RemoveProtectionCommand).CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task EncryptedDocument_BlankNewPasswords_ApplyStillEncrypts_NeverStripsProtection()
    {
        // THE core #638-shaped guarantee of this dialog: on an encrypted
        // document, clearing the new-password fields and clicking Apply
        // re-encrypts (empty passwords are a valid "no open prompt"
        // configuration) — it must never route to the remove-protection
        // path as an emergent side effect of empty text boxes.
        var applyCalled = false;
        var removeCalled = false;
        var vm = Make(
            isEncrypted: true,
            apply: (user, owner) =>
            {
                applyCalled = true;
                user.Should().BeNull();
                owner.Should().BeNull();
                return Task.FromResult<string?>("/tmp/out.pdf");
            },
            remove: () => { removeCalled = true; return Task.FromResult<string?>("/tmp/out.pdf"); });

        vm.CanApply.Should().BeTrue("an already-encrypted document can always be re-encrypted, even with blank fields");

        await vm.ApplyCommand.Execute();

        applyCalled.Should().BeTrue();
        removeCalled.Should().BeFalse("blank fields + Apply must NOT invoke the remove-protection path");
        vm.IsDone.Should().BeTrue();
    }

    [Fact]
    public async Task EncryptedDocument_WrongCurrentPassword_BlocksApplyWithoutInvokingTheDelegate()
    {
        var applyCalled = false;
        var vm = Make(
            isEncrypted: true,
            verify: candidate => candidate == "right",
            apply: (_, _) => { applyCalled = true; return Task.FromResult<string?>("/tmp/out.pdf"); });

        vm.CurrentPassword = "wrong";
        await vm.ApplyCommand.Execute();

        applyCalled.Should().BeFalse("a wrong current password must stop the operation before anything is written");
        vm.ErrorMessage.Should().Be("Current password is incorrect.");
        vm.IsDone.Should().BeFalse();
    }

    [Fact]
    public async Task EncryptedDocument_WrongCurrentPassword_BlocksRemoveWithoutInvokingTheDelegate()
    {
        var removeCalled = false;
        var vm = Make(
            isEncrypted: true,
            verify: candidate => candidate == "right",
            remove: () => { removeCalled = true; return Task.FromResult<string?>("/tmp/out.pdf"); });

        vm.CurrentPassword = "wrong";
        await vm.RemoveProtectionCommand.Execute();

        removeCalled.Should().BeFalse();
        vm.ErrorMessage.Should().Be("Current password is incorrect.");
    }

    [Fact]
    public async Task Apply_PassesFieldValuesThrough()
    {
        (string? User, string? Owner)? received = null;
        var vm = Make(
            isEncrypted: false,
            apply: (user, owner) =>
            {
                received = (user, owner);
                return Task.FromResult<string?>("/tmp/protected.pdf");
            });

        vm.NewUserPassword = "u-pass";

        vm.ConfirmNewUserPassword = "u-pass";
        vm.NewOwnerPassword = "o-pass";

        await vm.ApplyCommand.Execute();

        received.Should().NotBeNull();
        received!.Value.User.Should().Be("u-pass");
        received.Value.Owner.Should().Be("o-pass");
        vm.ResultMessage.Should().Contain("/tmp/protected.pdf");
    }

    [Fact]
    public async Task Apply_UserCancelledPicker_IsNotAnErrorAndNotDone()
    {
        var vm = Make(isEncrypted: false, apply: (_, _) => Task.FromResult<string?>(null));
        vm.NewUserPassword = "secret";
        vm.ConfirmNewUserPassword = "secret";

        await vm.ApplyCommand.Execute();

        vm.ErrorMessage.Should().BeNull();
        vm.ResultMessage.Should().BeNull();
        vm.IsDone.Should().BeFalse("cancelling the save picker should leave the dialog open and editable");
        vm.CanApply.Should().BeTrue();
    }

    [Fact]
    public async Task Apply_DelegateThrows_SurfacesErrorAndStaysEditable()
    {
        var vm = Make(
            isEncrypted: false,
            apply: (_, _) => Task.FromException<string?>(new InvalidOperationException("disk full")));
        vm.NewUserPassword = "secret";
        vm.ConfirmNewUserPassword = "secret";

        await vm.ApplyCommand.Execute();

        vm.ErrorMessage.Should().Contain("disk full");
        vm.IsDone.Should().BeFalse();
        vm.CanEditOptions.Should().BeTrue();
    }

    [Fact]
    public async Task Completed_FiresWithTheOutputPath_AndCommandsDisableAfterSuccess()
    {
        string? completedPath = null;
        var vm = Make(isEncrypted: true);
        vm.Completed += (_, path) => completedPath = path;

        await vm.ApplyCommand.Execute();

        completedPath.Should().Be("/tmp/out.pdf");
        vm.CanApply.Should().BeFalse("the operation is done; re-running against a stale dialog state is not offered");
        vm.CanRemove.Should().BeFalse();
    }

    // ── #2001: the new open password is typed twice ─────────────────────────

    [Fact]
    public void NewUserPassword_WithoutMatchingConfirmation_BlocksApplyAndSaysWhy()
    {
        var vm = Make(isEncrypted: false);

        vm.NewUserPassword = "secret";
        vm.CanApply.Should().BeFalse("an unconfirmed open password could lock the user out of the copy");
        ((ICommand)vm.ApplyCommand).CanExecute(null).Should().BeFalse();
        vm.PasswordMismatchMessage.Should().BeNull("no message before the confirmation is typed");

        vm.ConfirmNewUserPassword = "secreT";
        vm.CanApply.Should().BeFalse();
        vm.PasswordMismatchMessage.Should().NotBeNullOrEmpty();

        vm.ConfirmNewUserPassword = "secret";
        vm.CanApply.Should().BeTrue();
        ((ICommand)vm.ApplyCommand).CanExecute(null).Should().BeTrue();
        vm.PasswordMismatchMessage.Should().BeNull();
    }

    [Fact]
    public async Task Apply_RefusesMismatchedPasswords_EvenIfInvokedDirectly()
    {
        var called = false;
        var vm = Make(isEncrypted: true, apply: (_, _) => { called = true; return Task.FromResult<string?>("/tmp/x.pdf"); });
        vm.CurrentPassword = "right";
        vm.NewUserPassword = "one";
        vm.ConfirmNewUserPassword = "two";

        await vm.ApplyCommand.Execute().Catch(Observable.Return(System.Reactive.Unit.Default));

        called.Should().BeFalse("encryption must never run with a password the user did not type twice");
    }

    [Fact]
    public void RevealPasswords_TogglesTheMask()
    {
        var vm = Make(isEncrypted: false);

        vm.PasswordMaskChar.Should().Be('•');
        vm.RevealPasswords = true;
        vm.PasswordMaskChar.Should().Be('\0', "a zero PasswordChar shows the text");
        vm.RevealPasswords = false;
        vm.PasswordMaskChar.Should().Be('•');
    }

    // ---- #2086: permission boxes and the owner-only route ------------------------------------

    private static SecurityDialogViewModel MakeWithPermissions(
        bool isEncrypted, bool hasOpenPassword, long permissions,
        Func<string?, string?, int, Task<string?>>? apply = null,
        Func<Task<string?>>? removeProtection = null,
        Func<Task<string?>>? removeRestrictions = null)
        => new(
            isEncrypted,
            hasOpenPassword,
            new PdfPermissions(permissions),
            _ => true,
            apply ?? ((_, _, _) => Task.FromResult<string?>("/tmp/out.pdf")),
            removeProtection ?? (() => Task.FromResult<string?>("/tmp/out.pdf")),
            removeRestrictions ?? (() => Task.FromResult<string?>("/tmp/out.pdf")));

    [Theory]
    [InlineData(-3392L)]
    [InlineData(-24L)]
    [InlineData(4092L)]   // pdfium bug_644: the all-allowed bits stored unsigned
    [InlineData(-1028L)]
    public async Task Apply_WithUntouchedBoxes_WritesTheDocumentsOwnMask_BitForBit(long permissions)
    {
        int? written = null;
        var vm = MakeWithPermissions(true, true, permissions,
            apply: (_, _, p) => { written = p; return Task.FromResult<string?>("/tmp/out.pdf"); });

        vm.PermissionsChanged.Should().BeFalse();
        await vm.ApplyCommand.Execute();

        written.Should().Be(new PdfPermissions(permissions).RawValue,
            "#1548: Apply changes passwords, not restrictions, unless a box is changed");
    }

    [Fact]
    public void TheBoxes_StartAtTheDocumentsPermissions()
    {
        var vm = MakeWithPermissions(true, true, -3392);

        vm.AllowPrint.Should().BeFalse();
        vm.AllowPrintHighQuality.Should().BeFalse();
        vm.AllowCopy.Should().BeFalse();
        vm.AllowModify.Should().BeFalse();
        vm.AllowAnnotate.Should().BeFalse();
        vm.AllowFillForms.Should().BeFalse();
        vm.AllowAssemble.Should().BeFalse();
        vm.RestrictionSummary.Should().Contain("Printing").And.Contain("rearranging pages");
    }

    [Fact]
    public async Task ChangingABox_WritesMinusFourWithOnlyTheUncheckedBitsCleared()
    {
        int? written = null;
        var vm = MakeWithPermissions(true, true, -4,
            apply: (_, _, p) => { written = p; return Task.FromResult<string?>("/tmp/out.pdf"); });

        vm.AllowCopy = false;
        vm.AllowAssemble = false;
        vm.PermissionsChanged.Should().BeTrue();
        vm.NewOwnerPassword = "owner";
        await vm.ApplyCommand.Execute();

        written.Should().Be(unchecked((int)(0xFFFFFFFCu & ~(16u | 1024u))));
        vm.RestrictionSummary.Should().BeNull("the summary describes the open document, not the boxes");
    }

    [Fact]
    public void ReCheckingEveryBox_OnARestrictedDocument_AllowsEverything()
    {
        var vm = MakeWithPermissions(true, true, -3392);
        vm.AllowPrint = vm.AllowPrintHighQuality = vm.AllowCopy = vm.AllowModify =
            vm.AllowAnnotate = vm.AllowFillForms = vm.AllowAssemble = true;

        vm.SelectedPermissions.Should().Be(-4);
    }

    [Fact]
    public void OnAnUnencryptedDocument_ARestrictionNeedsItsOwnPassword()
    {
        var vm = MakeWithPermissions(false, false, -4);
        vm.CanApply.Should().BeFalse();

        vm.AllowPrint = false;

        vm.CanApply.Should().BeFalse("without a password to change permissions, anyone could lift the restriction");
        vm.GetErrors(nameof(vm.NewOwnerPassword)).Cast<object>().Should().ContainSingle();
        vm.NewOwnerPassword = "owner";
        vm.CanApply.Should().BeTrue();
        vm.GetErrors(nameof(vm.NewOwnerPassword)).Cast<object>().Should().BeEmpty();

        vm.NewOwnerPassword = "";
        vm.AllowPrint = true;
        vm.CanApply.Should().BeFalse("back to the document's own permissions: nothing to apply");
        vm.OwnerPasswordMessage.Should().BeNull();
    }

    [Fact]
    public void ARestriction_RefusesThePasswordToOpenAsThePasswordToChangePermissions()
    {
        var vm = MakeWithPermissions(false, false, -4);
        vm.AllowCopy = false;
        vm.NewOwnerPassword = "same";
        vm.NewUserPassword = vm.ConfirmNewUserPassword = "same";

        vm.CanApply.Should().BeFalse("whoever opens the copy would hold the password that lifts the restriction");
        vm.NewUserPassword = vm.ConfirmNewUserPassword = "other";
        vm.CanApply.Should().BeTrue();
    }

    [Fact]
    public void WithoutRestrictions_ThePasswordToOpenIsEnough()
    {
        var vm = MakeWithPermissions(false, false, -4);
        vm.NewUserPassword = vm.ConfirmNewUserPassword = "open";

        vm.CanApply.Should().BeTrue();
        vm.OwnerPasswordMessage.Should().BeNull();
    }

    [Fact]
    public async Task OwnerOnlyDocument_RemoveRunsRemoveRestrictions_WithoutCheckingAPassword()
    {
        var verified = false;
        var protectionRemoved = false;
        var restrictionsRemoved = false;
        var vm = new SecurityDialogViewModel(
            isEncrypted: true,
            hasOpenPassword: false,
            new PdfPermissions(-3392),
            _ => { verified = true; return true; },
            (_, _, _) => Task.FromResult<string?>(null),
            () => { protectionRemoved = true; return Task.FromResult<string?>("/tmp/a.pdf"); },
            () => { restrictionsRemoved = true; return Task.FromResult<string?>("/tmp/b.pdf"); });

        vm.ShowCurrentPassword.Should().BeFalse();
        vm.RemoveButtonText.Should().Be("Remove Restrictions...");
        vm.RemoveButtonAutomationName.Should().Be("Remove Restrictions");
        await vm.RemoveProtectionCommand.Execute();

        restrictionsRemoved.Should().BeTrue();
        protectionRemoved.Should().BeFalse("#1548 path 1: a blank password must not strip protection");
        verified.Should().BeFalse();
        vm.ResultMessage.Should().Be("Restrictions removed. Saved to /tmp/b.pdf");
    }

    [Fact]
    public void UserPasswordDocument_KeepsRemoveProtection()
    {
        var vm = MakeWithPermissions(true, true, -3392);

        vm.ShowCurrentPassword.Should().BeTrue();
        vm.RemoveRoutesToRestrictions.Should().BeFalse();
        vm.RemoveButtonText.Should().Be("Remove Protection");
        vm.RemoveButtonAutomationName.Should().Be("Remove Password Protection");
    }
}
