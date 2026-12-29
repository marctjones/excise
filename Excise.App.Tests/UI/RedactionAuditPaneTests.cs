using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Themes.Fluent2;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Redaction.Recovery;
using Excise.Core.Tests.Redaction.Recovery;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>The Redactions pane (#2962), through the window's view-model.</summary>
[Collection("AvaloniaTests")]
public sealed class RedactionAuditPaneTests : IDisposable
{
    private readonly ShownWindowTracker _windows = new();
    private readonly string _tempDir = Directory.CreateTempSubdirectory("excise-redactions-").FullName;

    public void Dispose()
    {
        _windows.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<MainWindowViewModel> OpenAsync(byte[]? pdf = null)
    {
        var vm = MainWindowViewModelTestFactory.Create();
        await LoadAsync(vm, pdf ?? RedactionAuditPdf.Build());
        return vm;
    }

    private async Task LoadAsync(MainWindowViewModel vm, byte[] pdf)
    {
        var path = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        await vm.LoadDocumentAsync(path);
    }

    private async Task<MainWindowViewModel> ReviewAsync(byte[]? pdf = null)
    {
        var vm = await OpenAsync(pdf);
        await vm.ReviewRedactionsCommand.Execute();
        await DoneAsync(vm);
        return vm;
    }

    private static async Task DoneAsync(MainWindowViewModel vm) =>
        (await UiWait.UntilAsync(() => !vm.RedactionAudit.Work.IsBusy)).Should().BeTrue("the check ends");

    private static List<RedactionAuditRow> Boxes(MainWindowViewModel vm) => vm.RedactionAudit.Rows.Where(r => r.HasResult).ToList();

    private static List<RedactionAuditRow> Others(MainWindowViewModel vm) => vm.RedactionAudit.Rows.Where(r => !r.HasResult).ToList();

    [FixedAvaloniaFact]
    public async Task Nothing_IsChecked_UntilTheMenuItemIsChosen()
    {
        var vm = await OpenAsync();
        vm.RedactionAudit.HasResult.Should().BeFalse();
        vm.IsRedactionAuditOffered.Should().BeFalse();

        await vm.ReviewRedactionsCommand.Execute();

        vm.IsRedactionAuditSidebarVisible.Should().BeTrue();
        await DoneAsync(vm);
        vm.RedactionAudit.HasResult.Should().BeTrue();
        vm.RedactionAudit.IsOutOfDate.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task EveryBox_IsListedInPageOrder_WithWhatCanBeRead()
    {
        var vm = await ReviewAsync();

        Boxes(vm).Select(r => (r.GroupTitle, r.Title, r.PageText, r.Text)).Should().Equal(
            ("Boxes and marks", "Dark box", "Page 1", "“Jane Doe” (covered text)"),
            (null, "Dark box", "Page 1", null),
            (null, "Redaction mark, not applied", "Page 2", "“4417 2208” (text in the marked area)"));
        Boxes(vm)[0].IsRecovered.Should().BeTrue();
        Boxes(vm)[1].ResultText.Should().Be("Nothing recovered");
        vm.RedactionAudit.CountText.Should().Be("3");
    }

    [FixedAvaloniaFact]
    public async Task AGuess_IsKeptApartFromWhatWasRead()
    {
        var vm = await ReviewAsync();
        Boxes(vm)[0].HasGuess.Should().BeFalse("the text itself came back");
        Boxes(vm)[1].HasText.Should().BeFalse();
        Boxes(vm)[1].Guess.Should().StartWith("Guess from the width: ").And.EndWith(" characters");
    }

    [FixedAvaloniaFact]
    public async Task WhatLiesUnderNoBox_IsListedBelow_AndDetailsAreOnlyNamed()
    {
        var vm = await ReviewAsync();

        var others = Others(vm);
        others[0].GroupTitle.Should().Be("Not under a box");
        others.Select(r => (r.Title, r.Text)).Should().Contain(("Invisible text", "draft for counsel"))
            .And.Contain(("Comment", "Ask for more"));
        others[^1].Title.Should().Be("Document details and links");
        vm.RedactionAudit.Rows.Should().NotContain(r => r.AutomationName.Contains("Ann Example"), "almost every file has an author");
    }

    [FixedAvaloniaFact]
    public async Task NextAndPrevious_GoFromPlaceToPlace_AndMarkIt()
    {
        var vm = await ReviewAsync();
        var pane = vm.RedactionAudit;
        PdfPageRect? revealed = null;
        pane.RevealRequested += (_, area) => revealed = area;
        var places = pane.Rows.Count(r => r.PageNumber != null);

        await pane.NextCommand.Execute();
        pane.Selected.Should().BeSameAs(pane.Rows[0]);
        pane.PositionText.Should().Be($"1 of {places}");
        await pane.NextCommand.Execute();
        await pane.NextCommand.Execute();
        vm.CurrentPageIndex.Should().Be(1);
        revealed!.Value.PageNumber.Should().Be(2);
        vm.MarkedRedactionAuditArea.Should().Be(revealed);

        pane.Selected = pane.Rows[0];
        vm.CurrentPageIndex.Should().Be(0);
        await pane.PreviousCommand.Execute();
        pane.PositionText.Should().Be($"{places} of {places}", "before the first comes the last");
        pane.Selected!.PageNumber.Should().NotBeNull("a row without a place is passed over");

        vm.SelectSidebarPane(SidebarPane.Thumbnails);
        vm.MarkedRedactionAuditArea.Should().BeNull("a closed pane marks nothing");
    }

    [FixedAvaloniaFact]
    public async Task HidingEmptyBoxes_LeavesTheOthers_AndTheirHeading()
    {
        var vm = await ReviewAsync();
        vm.RedactionAudit.CanFilter.Should().BeTrue();

        vm.RedactionAudit.OnlyWithFindings = true;

        Boxes(vm).Select(r => r.IsNothing).Should().Equal(false, false);
        Boxes(vm)[0].GroupTitle.Should().Be("Boxes and marks");
        vm.RedactionAudit.CountText.Should().Be("3", "the boxes are still there");
        vm.RedactionAudit.OnlyWithFindings = false;
        Boxes(vm).Should().HaveCount(3);
    }

    [FixedAvaloniaFact]
    public async Task ARedactedDocument_HasNothingToRead()
    {
        var original = RedactionAuditPdf.Build();
        SavedPdfLeakScanner.FindTerm(original, "Jane Doe").Should().NotBeEmpty();
        using var document = PdfDocument.Open(original);
        document.RedactText("Jane Doe", new RedactionOptions { DrawBox = true });
        var redacted = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(redacted, "Jane Doe").Should().BeEmpty();

        var vm = await ReviewAsync(redacted);
        Boxes(vm).Where(r => r.PageNumber == 1).Should().OnlyContain(r => !r.HasText);
    }

    /// <summary>The text is only in the file, in the version before the last one. A document written out again has lost it.</summary>
    [FixedAvaloniaFact]
    public async Task AnEarlierVersionInTheFile_IsChecked()
    {
        var vm = await ReviewAsync(RecoveryFixtureBuilder.IncrementalUpdate(
            RecoveryFixtureBuilder.TextUnderBox("PRIORSECRET", drawBox: false), "BT /F1 14 Tf 72 700 Td (REDACTED) Tj ET\n"));

        Others(vm).Should().Contain(r => r.Title == "Earlier version of the file" && r.Text == "PRIORSECRET" && r.PageNumber == 1);
    }

    [FixedAvaloniaFact]
    public async Task AnEdit_MakesTheListOutOfDate_AndIsPartOfTheNextCheck()
    {
        var vm = await ReviewAsync();

        await vm.PageOrganization.RemovePagesCommand.Execute();

        vm.RedactionAudit.IsOutOfDate.Should().BeTrue();
        await vm.ReviewRedactionsCommand.Execute();
        await DoneAsync(vm);
        vm.RedactionAudit.IsOutOfDate.Should().BeFalse();
        Boxes(vm).Should().ContainSingle("page 1 is gone").Which.PageNumber.Should().Be(1);
    }

    [FixedAvaloniaFact]
    public async Task Stopping_LeavesNoList()
    {
        var vm = await OpenAsync(HiddenContentPdf.Plain(400));
        await vm.ReviewRedactionsCommand.Execute();
        vm.RedactionAudit.Work.IsBusy.Should().BeTrue();
        await vm.RedactionAudit.StopCommand.Execute();
        await DoneAsync(vm);
        vm.RedactionAudit.HasResult.Should().BeFalse();
        vm.RedactionAudit.WasStopped.Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public async Task ClosingTheDocument_TakesBothChecksAway_AndBringsBackThePaneBefore()
    {
        var vm = await OpenAsync();
        vm.IsCopyHistorySidebarVisible = true;
        await vm.ReviewRedactionsCommand.Execute();
        await vm.ReviewHiddenContentCommand.Execute();
        vm.IsRedactionAuditOffered.Should().BeTrue("the switcher goes back to it");
        vm.ChosenSidebarPaneName.Should().Be("CopyHistory", "the next start must not open a check");

        await LoadAsync(vm, HiddenContentPdf.Plain());

        vm.IsRedactionAuditOffered.Should().BeFalse();
        vm.IsHiddenContentOffered.Should().BeFalse();
        vm.IsCopyHistorySidebarVisible.Should().BeTrue();
        vm.RedactionAudit.HasRows.Should().BeFalse();
        vm.RedactionAudit.Work.IsBusy.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task ThePane_NeverSaysThatADocumentIsClean()
    {
        var vm = await OpenAsync(HiddenContentPdf.Plain());
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1200, Height = 800 });
        window.FindControl<MenuItem>("ReviewRedactionsMenuItem")!.Command!.Execute(null);
        await DoneAsync(vm);

        var pane = window.FindControl<RedactionAuditPaneView>("RedactionAuditPanel")!;
        pane.IsVisible.Should().BeTrue();
        pane.FindControl<TextBlock>("NoRedactionBoxes")!.IsVisible.Should().BeTrue();
        pane.FindControl<TextBlock>("RedactionAuditLimit")!.Text.Should().Contain("does not prove").And.Contain("not checked");
        pane.FindControl<Button>("ReviewHiddenContentFromRedactionsButton")!.IsEffectivelyVisible.Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public async Task TheRows_ShowTheResultAndTheText()
    {
        var vm = await OpenAsync();
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 1000 };
        window.Styles.Add(new Fluent2Theme()); // rows need the theme's list box
        _windows.Show(window);
        await vm.ReviewRedactionsCommand.Execute();
        await DoneAsync(vm);
        var pane = window.FindControl<RedactionAuditPaneView>("RedactionAuditPanel")!;

        (await UiWait.UntilAsync(() => Shown("“Jane Doe” (covered text)") != null, window)).Should().BeTrue();
        Shown("Recovered")!.Classes.Should().Contain("error");
        Shown("Nothing recovered")!.Classes.Should().Contain("caption").And.NotContain("error");

        TextBlock? Shown(string text) => pane.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(t => t.IsEffectivelyVisible && t.Text == text);
    }

    [Fact]
    public void AKindWithManyFindings_IsCutShort_AndCounted()
    {
        var builder = new RecoveryReportBuilder();
        for (var i = 0; i < 50; i++)
            builder.AddFinding(RecoveredFinding.Certain(RecoveryScanner.Channels.Xfa, $"XFA field f{i}", $"value {i}", null));

        var rows = RedactionAuditRow.From(builder.Build());

        rows.Should().HaveCount(RedactionAuditRow.MostOfAKind + 1);
        rows[^1].Text.Should().Be("30 more");
    }

    [Fact]
    public void WhatWasNotReadInFull_IsNamed()
    {
        RedactionAuditWords.Incomplete(["covered-image", "ocr-differential", "xfa"]).Should().BeNull("the pane says so for every document");
        RedactionAuditWords.Incomplete(["prior-revision (partial)", "hidden-text (partial)", "spacing (partial)"])
            .Should().Be("Not read in full: earlier versions of the file, the content of some pages. They may hold more.");
    }
}
