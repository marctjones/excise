using System;
using System.IO;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2464: the redaction-matching and keep-attachments choices moved out of Preferences into an
/// Apply Redactions dialog shown before the save picker. What the user confirms there must reach
/// the engine for THIS copy, be saved for the next one, and leave every other redaction
/// preference alone; Cancel must apply and change nothing.
/// </summary>
[Collection("AvaloniaTests")]
public class ApplyRedactionsDialogFlowTests
{
    private readonly string _tempDir;

    public ApplyRedactionsDialogFlowTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "excise-2464", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ConfirmedChoices_ReachTheEngine_AndAreSaved_OtherPreferencesKept()
    {
        var seed = new WindowSettings
        {
            Redaction = new RedactionPreferences
            {
                Profile = Excise.Core.Redaction.RedactionProfile.Maximum,
                MetadataPolicy = Excise.Core.Redaction.CarrierScrubMode.RemoveWhole,
            },
        };
        var store = new InMemorySettingsStore(seed);
        var presenter = new ScriptedPresenter(dialog =>
        {
            dialog.WholeWord = true;
            dialog.IgnoreAccents = false;
            dialog.KeepAttachments = true;
            dialog.ConfirmCommand.Execute().Subscribe();
        });
        var vm = await LoadWithPendingMarkAsync(store, presenter);
        vm.RedactionPreferences = seed.Redaction with { };

        RedactedCopyRequest? captured = null;
        vm.SetRedactedSavePathProviderForTests(_ => Task.FromResult<string?>(Path.Combine(_tempDir, "out.pdf")));
        vm.SetRedactedCopyRunnerForTests(request =>
        {
            captured = request;
            throw new InvalidOperationException("stop before writing");
        });

        await vm.ApplyAllRedactionsCommand!.Execute();

        presenter.Shown.Should().NotBeNull("Apply asks for the matching choices before the save picker");
        presenter.Shown!.PendingCount.Should().Be(1);
        captured.Should().NotBeNull("a confirmed dialog goes on to the redaction");
        var options = captured!.Application.Redaction;
        options.WholeWord.Should().BeTrue("the choice made in the dialog applies to this copy");
        options.IgnoreAccents.Should().BeFalse();
        options.KeepAttachments.Should().BeTrue();
        options.Profile.Should().Be(Excise.Core.Redaction.RedactionProfile.Maximum,
            "the dialog must not loosen the profile chosen in Settings");

        var saved = store.Load().Redaction;
        saved.WholeWord.Should().BeTrue("the next apply starts from the user's last choice");
        saved.IgnoreAccents.Should().BeFalse();
        saved.KeepAttachments.Should().BeTrue();
        saved.MatchHyphenAsSpace.Should().BeTrue("an untouched choice keeps its value");
        saved.Profile.Should().Be(Excise.Core.Redaction.RedactionProfile.Maximum);
        saved.MetadataPolicy.Should().Be(Excise.Core.Redaction.CarrierScrubMode.RemoveWhole);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Cancel_AppliesNothing_AndChangesNoPreference()
    {
        var store = new InMemorySettingsStore();
        var presenter = new ScriptedPresenter(dialog =>
        {
            dialog.WholeWord = true;
            dialog.CancelCommand.Execute().Subscribe();
        });
        var vm = await LoadWithPendingMarkAsync(store, presenter);
        var updatesBefore = store.UpdateCount;

        var pickerAsked = false;
        vm.SetRedactedSavePathProviderForTests(_ =>
        {
            pickerAsked = true;
            return Task.FromResult<string?>(null);
        });

        await vm.ApplyAllRedactionsCommand!.Execute();

        presenter.Shown.Should().NotBeNull();
        pickerAsked.Should().BeFalse("Cancel stops before the save picker");
        vm.RedactionWorkflow.PendingCount.Should().Be(1, "the mark is still pending");
        vm.RedactionPreferences.WholeWord.Should().BeFalse("a cancelled dialog changes no preference");
        store.UpdateCount.Should().Be(updatesBefore, "a cancelled dialog writes nothing");
    }

    [Theory]
    [InlineData(WidthPolicy.OvershootPreserveLayout, true, WidthPolicy.FixedMarker)]
    [InlineData(WidthPolicy.OvershootPreserveLayout, false, WidthPolicy.OvershootPreserveLayout)]
    [InlineData(WidthPolicy.CollapsePreserveLayout, false, WidthPolicy.CollapsePreserveLayout)]
    [InlineData(WidthPolicy.CloseGap, true, WidthPolicy.CloseGap)]
    [InlineData(WidthPolicy.FixedMarker, false, WidthPolicy.OvershootPreserveLayout)]
    public void HidingTheWidth_ChangesTheWidthOnlyWhenTheChoiceDoes(WidthPolicy saved, bool hide, WidthPolicy expected)
    {
        var preferences = new RedactionPreferences { Width = saved };
        var dialog = new ApplyRedactionsDialogViewModel(preferences, pendingCount: 1, hasWords: true);
        dialog.CanHideWidth.Should().BeTrue();
        dialog.HideWidth.Should().Be(saved is WidthPolicy.CloseGap or WidthPolicy.FixedMarker);

        dialog.HideWidth = hide;

        dialog.ApplyTo(preferences).ToOptions().Width.Should().Be(expected);
    }

    [Theory]
    [InlineData(RedactionProfile.Standard, false)]   // only drawn areas, which keep their own box
    [InlineData(RedactionProfile.Maximum, true)]     // hides the width already
    public void HidingTheWidth_IsNotOffered_WhereItChangesNothing(RedactionProfile profile, bool hasWords)
    {
        var preferences = new RedactionPreferences { Profile = profile };
        var dialog = new ApplyRedactionsDialogViewModel(preferences, pendingCount: 1, hasWords: hasWords);

        dialog.CanHideWidth.Should().BeFalse();
        dialog.ApplyTo(preferences).Width.Should().Be(preferences.Width);
    }

    [Fact]
    public void ResetToDefaults_InPreferences_KeepsTheChoicesMadeInTheApplyDialog()
    {
        var prefs = new PreferencesViewModel
        {
            RedactionPreferences = new RedactionPreferences
            {
                WholeWord = true,
                MatchWordForms = true,
                KeepAttachments = true,
                Profile = Excise.Core.Redaction.RedactionProfile.Maximum,
            },
        };

        prefs.ResetToDefaultsCommand.Execute().Subscribe();

        prefs.RedactionPreferences.Profile.Should().Be(Excise.Core.Redaction.RedactionProfile.Standard,
            "what Preferences shows is reset");
        prefs.RedactionPreferences.WholeWord.Should().BeTrue(
            "Preferences no longer shows the matching choices, so it must not reset them unseen");
        prefs.RedactionPreferences.MatchWordForms.Should().BeTrue();
        prefs.RedactionPreferences.KeepAttachments.Should().BeTrue();
    }

    private async Task<MainWindowViewModel> LoadWithPendingMarkAsync(ISettingsStore store, IDialogPresenter presenter)
    {
        var sourcePath = Path.Combine(_tempDir, "source.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "SECRET2464");
        var vm = MainWindowViewModelTestFactory.Create(settingsStore: store, dialogPresenter: presenter);
        await vm.LoadDocumentAsync(sourcePath);
        vm.IsRedactionMode = true;
        vm.RedactionWorkflow.MarkArea(
            PdfPageRect.FromContentPoints(1, new PdfRectangle(40, 660, 500, 740)),
            "SECRET2464");
        return vm;
    }

    /// <summary>A presenter with an owner that answers the Apply Redactions dialog as told.</summary>
    private sealed class ScriptedPresenter(Action<ApplyRedactionsDialogViewModel> answer) : IDialogPresenter
    {
        public ApplyRedactionsDialogViewModel? Shown { get; private set; }

        public bool HasOwner => true;

        public Task ShowDialogAsync(object dialogViewModel)
        {
            if (dialogViewModel is ApplyRedactionsDialogViewModel dialog)
            {
                Shown = dialog;
                answer(dialog);
            }
            return Task.CompletedTask;
        }

        public void ShowAbout()
        {
        }

        public void ShowKeyboardShortcuts(Excise.App.Models.KeyboardShortcutSheet sheet)
        {
        }

        public void ShowUserGuide(Excise.App.Models.UserGuide guide) { }
        public bool TryCloseInvoiceData() => false;
        public void ShowInvoiceData(Excise.App.Models.InvoiceReport report) { }
    }
}
