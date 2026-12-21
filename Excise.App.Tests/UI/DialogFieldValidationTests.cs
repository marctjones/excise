using System.Reactive.Linq;
using AwesomeAssertions;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Excise.App.Automation;
using Excise.App.Services.Printing;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2475: a refused dialog entry marks the field it is about, through INotifyDataErrorInfo, and a
/// screen reader hears the error as that field's description.
/// </summary>
[Collection("AvaloniaTests")]
public class DialogFieldValidationTests
{
    [Fact]
    public void Print_EachWrongFieldCarriesItsOwnError_AndEditingAFieldClearsIt()
    {
        var vm = new LinuxPrintDialogViewModel([new CupsPrintQueue("Q", "idle", true)], pageCount: 9)
        {
            CopiesText = "0",
            PageRangeText = "12-14",
        };

        vm.TryConfirm().Should().BeFalse();
        vm.HasErrors.Should().BeTrue();
        vm.GetErrors(nameof(vm.CopiesText)).Cast<string>().Should().ContainSingle().Which.Should().Contain("Copies");
        vm.GetErrors(nameof(vm.PageRangeText)).Cast<string>().Should().ContainSingle().Which.Should().Contain("page range");
        vm.GetErrors(nameof(vm.SelectedQueue)).Cast<string>().Should().BeEmpty();
        vm.ValidationError.Should().Contain("Copies", "the summary is the first wrong field's error");

        vm.CopiesText = "2";
        vm.GetErrors(nameof(vm.CopiesText)).Cast<string>().Should().BeEmpty("typing in a field clears its error");
        vm.GetErrors(nameof(vm.PageRangeText)).Cast<string>().Should().NotBeEmpty();

        vm.PageRangeText = "2-3";
        vm.TryConfirm().Should().BeTrue();
        vm.HasErrors.Should().BeFalse();
        vm.ValidationError.Should().BeNull();
    }

    [FixedAvaloniaFact]
    public async Task Print_TheRefusedFieldIsMarkedInTheWindow_AndAnnounced()
    {
        var vm = new LinuxPrintDialogViewModel([new CupsPrintQueue("Q", "idle", true)], pageCount: 4) { CopiesText = "many" };
        var window = new LinuxPrintDialog { DataContext = vm };
        window.Show();
        try
        {
            await KeyboardTestHelpers.FlushDispatcherAsync();
            vm.TryConfirm().Should().BeFalse();
            window.UpdateLayout();

            var copies = window.FindControl<TextBox>("LinuxPrintCopiesBox")!;
            DataValidationErrors.GetHasErrors(copies).Should().BeTrue();
            DataValidationErrors.GetHasErrors(window.FindControl<TextBox>("LinuxPrintPageRangeBox")!).Should().BeFalse();
            copies.GetVisualDescendants().OfType<TextBlock>().Should().Contain(t => t.Text != null && t.Text.StartsWith("Copies must be", StringComparison.Ordinal));
            ControlAutomationPeer.CreatePeerForElement(copies).GetHelpText().Should().StartWith("Copies must be");
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void Security_PasswordMismatch_IsOnTheConfirmationField()
    {
        var vm = new SecurityDialogViewModel(
            isEncrypted: false,
            verifyCurrentPassword: _ => true,
            applyAsync: (_, _, _) => Task.FromResult<string?>(null),
            removeProtectionAsync: () => Task.FromResult<string?>(null));

        vm.NewUserPassword = "abc";
        vm.ConfirmNewUserPassword = "abd";
        vm.GetErrors(nameof(vm.ConfirmNewUserPassword)).Cast<string>().Should().ContainSingle()
            .Which.Should().Be("The two new user passwords do not match.");
        vm.ConfirmNewUserPassword = "abc";
        vm.HasErrors.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task Security_AFieldWithItsOwnHelp_StillAnnouncesItsError()
    {
        var vm = new SecurityDialogViewModel(
            isEncrypted: true,
            verifyCurrentPassword: candidate => candidate == "right",
            applyAsync: (_, _, _) => Task.FromResult<string?>("/tmp/x.pdf"),
            removeProtectionAsync: () => Task.FromResult<string?>(null));
        var window = new SecurityDialog { DataContext = vm };
        window.Show();
        try
        {
            await KeyboardTestHelpers.FlushDispatcherAsync();
            var field = window.FindControl<TextBox>("CurrentPasswordBox")!;
            var peer = ControlAutomationPeer.CreatePeerForElement(field);
            peer.GetHelpText().Should().StartWith("The password that currently protects");

            vm.CurrentPassword = "wrong";
            await vm.ApplyCommand.Execute();
            window.UpdateLayout();
            peer.GetHelpText().Should().Be(
                "Current password is incorrect. The password that currently protects this document. Required before applying any change.");
            vm.FooterErrorMessage.Should().BeNull();

            vm.CurrentPassword = "right";
            window.UpdateLayout();
            peer.GetHelpText().Should().StartWith("The password that currently protects", "the error leaves with the edit");
        }
        finally
        {
            window.Close();
        }
    }

    [Theory]
    [InlineData(null, "Help.", "Help.")]
    [InlineData(new object[] { "Wrong." }, "Help.", "Wrong. Help.")]
    [InlineData(new object[] { "Wrong." }, null, "Wrong.")]
    public void Describe_PutsTheErrorBeforeTheHelp(object[]? errors, string? help, string expected) =>
        FieldAccessibility.Describe(errors, help).Should().Be(expected);
}
