using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.Objects.Encryption;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Drives the real <see cref="SecurityDialog"/> window (#641) through
/// headless REAL mouse clicks (pointer press/release through the window,
/// not RaiseEvent or direct command invocation — the discipline that caught
/// a real CanExecute→IsEnabled wiring bug in #658's dialog). The
/// crypto/save-picker delegates are faked; the encryption writer itself is
/// covered by <c>PdfDocumentWriterEncryptionTests</c> and the
/// qpdf/mutool/Ghostscript interop suite.
/// </summary>
[Collection("AvaloniaTests")]
public class SecurityDialogUiTests
{
    [FixedAvaloniaFact]
    public async Task ApplyClick_OnUnencryptedDocumentWithPassword_RunsApplyAndShowsResult()
    {
        var applied = false;
        var vm = new SecurityDialogViewModel(
            isEncrypted: false,
            verifyCurrentPassword: _ => true,
            applyAsync: (user, _) =>
            {
                applied = true;
                user.Should().Be("secret");
                return Task.FromResult<string?>("/tmp/protected.pdf");
            },
            removeProtectionAsync: () => Task.FromResult<string?>(null));

        // The notice that shows the result gets its template from the app's styles, which must be in
        // place before the window is built, as they are in the app.
        var theme = new Styles
        {
            new global::Avalonia.Themes.Fluent2.Fluent2Theme(),
            new global::Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://Excise.App.Shared/"))
            { Source = new Uri("avares://Excise.App.Shared/Styles/Controls.axaml") },
        };
        Application.Current!.Styles.Add(theme);
        var window = new SecurityDialog { DataContext = vm };
        window.Show();
        try
        {
            window.UpdateLayout();
            await KeyboardTestHelpers.FlushDispatcherAsync();

            var applyButton = FindButtonByName(window, "Apply Security Settings");
            applyButton.Should().NotBeNull();
            applyButton!.IsEnabled.Should().BeFalse("no password entered yet — nothing to protect");

            vm.NewUserPassword = "secret";

            vm.ConfirmNewUserPassword = "secret";
            await KeyboardTestHelpers.FlushDispatcherAsync();
            applyButton.IsEnabled.Should().BeTrue("a password is now entered");

            await ClickAsync(window, applyButton);

            applied.Should().BeTrue("a real click on Apply must reach the apply delegate");
            vm.ResultMessage.Should().Contain("/tmp/protected.pdf");

            window.UpdateLayout();
            window.GetVisualDescendants().OfType<TextBlock>()
                .Should().Contain(t => t.Text == vm.ResultMessage && t.IsEffectivelyVisible && t.Bounds.Height > 0,
                    "the result must actually render in the window, not just live on the view model");
        }
        finally
        {
            window.Close();
            Application.Current!.Styles.Remove(theme);
        }
    }

    [FixedAvaloniaFact]
    public async Task RemoveProtectionButton_IsHiddenOnUnencryptedDocuments()
    {
        var vm = new SecurityDialogViewModel(
            isEncrypted: false,
            verifyCurrentPassword: _ => true,
            applyAsync: (_, _) => Task.FromResult<string?>(null),
            removeProtectionAsync: () => Task.FromResult<string?>(null));

        var window = new SecurityDialog { DataContext = vm };
        window.Show();
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        var removeButton = FindButtonByName(window, "Remove Password Protection");
        removeButton.Should().NotBeNull();
        removeButton!.IsVisible.Should().BeFalse("an unencrypted document has no protection to remove");
    }

    [FixedAvaloniaFact]
    public async Task BlankFieldsThenApplyClick_OnEncryptedDocument_ReEncrypts_DoesNotStripProtection()
    {
        // The #638-shaped guarantee, exercised through the real UI: on an
        // already-encrypted document, clearing the password fields and
        // clicking Apply must invoke the APPLY (re-encrypt) delegate, never
        // the remove-protection one.
        var applied = false;
        var removed = false;
        var vm = new SecurityDialogViewModel(
            isEncrypted: true,
            verifyCurrentPassword: _ => true,
            applyAsync: (user, owner) =>
            {
                applied = true;
                user.Should().BeNull("blank field means empty password, still encrypted");
                owner.Should().BeNull();
                return Task.FromResult<string?>("/tmp/still-protected.pdf");
            },
            removeProtectionAsync: () => { removed = true; return Task.FromResult<string?>("/tmp/unprotected.pdf"); });

        var window = new SecurityDialog { DataContext = vm };
        window.Show();
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        var applyButton = FindButtonByName(window, "Apply Security Settings");
        applyButton.Should().NotBeNull();
        applyButton!.IsEnabled.Should().BeTrue("an encrypted document can always be re-encrypted");

        await ClickAsync(window, applyButton);

        applied.Should().BeTrue();
        removed.Should().BeFalse("blank fields + Apply must never silently strip protection");
    }

    [FixedAvaloniaFact]
    public async Task RemoveProtectionClick_OnEncryptedDocument_InvokesOnlyTheRemovalDelegate()
    {
        var applied = false;
        var removed = false;
        var vm = new SecurityDialogViewModel(
            isEncrypted: true,
            verifyCurrentPassword: _ => true,
            applyAsync: (_, _) => { applied = true; return Task.FromResult<string?>("/tmp/x.pdf"); },
            removeProtectionAsync: () => { removed = true; return Task.FromResult<string?>("/tmp/unprotected.pdf"); });

        var window = new SecurityDialog { DataContext = vm };
        window.Show();
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        var removeButton = FindButtonByName(window, "Remove Password Protection");
        removeButton.Should().NotBeNull();
        removeButton!.IsVisible.Should().BeTrue();
        removeButton.IsEnabled.Should().BeTrue();

        await ClickAsync(window, removeButton);

        removed.Should().BeTrue("a real click on Remove Protection must reach the removal delegate");
        applied.Should().BeFalse();
        vm.ResultMessage.Should().Contain("/tmp/unprotected.pdf");
    }

    [FixedAvaloniaFact]
    public async Task WrongCurrentPasswordThenApplyClick_ShowsErrorInTheWindow()
    {
        var vm = new SecurityDialogViewModel(
            isEncrypted: true,
            verifyCurrentPassword: candidate => candidate == "right",
            applyAsync: (_, _) => Task.FromResult<string?>("/tmp/x.pdf"),
            removeProtectionAsync: () => Task.FromResult<string?>(null));

        var window = new SecurityDialog { DataContext = vm };
        window.Show();
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        vm.CurrentPassword = "wrong";
        var applyButton = FindButtonByName(window, "Apply Security Settings")!;
        await ClickAsync(window, applyButton);

        vm.ErrorMessage.Should().Be("Current password is incorrect.");
        window.UpdateLayout();
        // #2475: the error is drawn on the field it is about, not in the footer bar.
        var field = window.FindControl<TextBox>("CurrentPasswordBox")!;
        DataValidationErrors.GetHasErrors(field).Should().BeTrue();
        field.GetVisualDescendants().OfType<TextBlock>()
            .Should().Contain(t => t.Text == "Current password is incorrect.", "the error must actually render in the window");
        FindTextByContent(window, "Current password is incorrect.").Should().BeNull("the field says it; the footer does not repeat it");
    }

    [FixedAvaloniaFact]
    public async Task CloseClick_ClosesTheWindow()
    {
        var vm = new SecurityDialogViewModel(
            isEncrypted: false,
            verifyCurrentPassword: _ => true,
            applyAsync: (_, _) => Task.FromResult<string?>(null),
            removeProtectionAsync: () => Task.FromResult<string?>(null));

        var window = new SecurityDialog { DataContext = vm };
        window.Show();
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        var closed = false;
        window.Closed += (_, _) => closed = true;

        var closeButton = FindButtonByName(window, "Close Security Dialog")!;
        await ClickAsync(window, closeButton);

        closed.Should().BeTrue("the code-behind must wire CloseRequested to actually closing the window");
    }

    /// <summary>
    /// #2086 / #1548 path 1, in the real window: on an encrypted document with no open password the
    /// Current password field is gone and the extra button is Remove Restrictions…, whose click
    /// reaches only the remove-restrictions delegate.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task OwnerOnlyDocument_ShowsRemoveRestrictions_AndAClickReachesOnlyThatDelegate()
    {
        var protectionRemoved = false;
        var restrictionsRemoved = false;
        var vm = new SecurityDialogViewModel(
            isEncrypted: true,
            hasOpenPassword: false,
            new PdfPermissions(-3392),
            verifyCurrentPassword: _ => true,
            applyAsync: (_, _, _) => Task.FromResult<string?>(null),
            removeProtectionAsync: () => { protectionRemoved = true; return Task.FromResult<string?>("/tmp/a.pdf"); },
            removeRestrictionsAsync: () => { restrictionsRemoved = true; return Task.FromResult<string?>("/tmp/b.pdf"); });

        var window = new SecurityDialog { DataContext = vm };
        window.Show();
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        CollectControls(window).OfType<TextBox>().Single(t => t.Name == "CurrentPasswordBox")
            .IsEffectivelyVisible.Should().BeFalse("there is no open password to check");
        FindButtonByName(window, "Remove Password Protection").Should().BeNull();
        var button = FindButtonByName(window, "Remove Restrictions");
        button.Should().NotBeNull();
        button!.Content.Should().Be("Remove Restrictions...");
        FindTextByContent(window, "This document restricts: Printing, copying text and images, changing the content, " +
                                  "adding comments, filling in forms and rearranging pages.")
            .Should().NotBeNull("the dialog says what the document restricts");

        await ClickAsync(window, button);

        restrictionsRemoved.Should().BeTrue();
        protectionRemoved.Should().BeFalse();
        window.Close();
    }

    /// <summary>#2086: the permission boxes are real check boxes bound to the view-model, started at /P.</summary>
    [FixedAvaloniaFact]
    public async Task PermissionCheckBoxes_StartAtTheDocumentsMask_AndAClickChangesIt()
    {
        int? written = null;
        var vm = new SecurityDialogViewModel(
            isEncrypted: true,
            hasOpenPassword: true,
            new PdfPermissions(-4 & ~16L), // copy denied
            verifyCurrentPassword: _ => true,
            applyAsync: (_, _, p) => { written = p; return Task.FromResult<string?>("/tmp/x.pdf"); },
            removeProtectionAsync: () => Task.FromResult<string?>(null),
            removeRestrictionsAsync: () => Task.FromResult<string?>(null));

        var window = new SecurityDialog { DataContext = vm };
        window.Show();
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        CheckBox Box(string name) => CollectControls(window).OfType<CheckBox>().Single(c => c.Name == name);
        Box("AllowCopyCheckBox").IsChecked.Should().BeFalse();
        Box("AllowPrintCheckBox").IsChecked.Should().BeTrue();

        await ClickAsync(window, Box("AllowCopyCheckBox"));
        vm.AllowCopy.Should().BeTrue("a real click toggles the bound permission");
        await ClickAsync(window, Box("AllowPrintCheckBox"));
        Box("AllowPrintHighQualityCheckBox").IsEnabled.Should().BeFalse("high-quality printing needs printing");

        window.GetVisualDescendants().OfType<TextBlock>()
            .Should().Contain(t => t.Text == vm.OwnerPasswordMessage, "the dialog says why Apply is off");
        vm.NewOwnerPassword = "owner";
        await KeyboardTestHelpers.FlushDispatcherAsync();
        window.UpdateLayout();
        await ClickAsync(window, FindButtonByName(window, "Apply Security Settings")!);

        written.Should().Be(-8, "copy now allowed, printing denied, every other bit as -4");
        window.Close();
    }

    /// <summary>
    /// Real headless click: pointer press + release routed through the
    /// window — raising Button.ClickEvent alone does not run ButtonBase's
    /// OnClick/Command-execution logic.
    /// </summary>
    private static async Task ClickAsync(Window window, Control control)
    {
        var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
        var pointInWindow = control.TranslatePoint(center, window) ?? default;
        window.MouseDown(pointInWindow, MouseButton.Left);
        window.MouseUp(pointInWindow, MouseButton.Left);
        await KeyboardTestHelpers.FlushDispatcherAsync();
        await KeyboardTestHelpers.FlushDispatcherAsync();
    }

    private static Button? FindButtonByName(global::Avalonia.LogicalTree.ILogical root, string automationName) =>
        CollectControls(root)
            .OfType<Button>()
            .FirstOrDefault(button => AutomationProperties.GetName(button) == automationName);

    private static TextBlock? FindTextByContent(global::Avalonia.LogicalTree.ILogical root, string text) =>
        CollectControls(root)
            .OfType<TextBlock>()
            .FirstOrDefault(tb => string.Equals(tb.Text, text, StringComparison.Ordinal));

    private static System.Collections.Generic.IEnumerable<Control> CollectControls(global::Avalonia.LogicalTree.ILogical root)
    {
        var stack = new System.Collections.Generic.Stack<global::Avalonia.LogicalTree.ILogical>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is Control control)
                yield return control;

            foreach (var child in node.LogicalChildren)
                stack.Push(child);
        }
    }
}
