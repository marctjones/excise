using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Themes.Fluent2;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Redaction;
using Excise.TestSupport;
using Excise.TestSupport.Redaction.Recovery;
using Excise.Unredact;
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
        await vm.HiddenReview.ReviewRedactionsCommand.Execute();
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
        vm.Sidebar.IsRedactionAuditOffered.Should().BeFalse();

        await vm.HiddenReview.ReviewRedactionsCommand.Execute();

        vm.Sidebar.IsRedactionAuditSidebarVisible.Should().BeTrue();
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
        Boxes(vm)[1].ResultText.Should().Be("Nothing recovered");
        Boxes(vm)[1].Guess.Should().StartWith("Guess, these fit: ").And.EndWith("?");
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

        vm.Sidebar.SelectSidebarPane(SidebarPane.Thumbnails);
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
        await vm.HiddenReview.ReviewRedactionsCommand.Execute();
        await DoneAsync(vm);
        vm.RedactionAudit.IsOutOfDate.Should().BeFalse();
        Boxes(vm).Should().ContainSingle("page 1 is gone").Which.PageNumber.Should().Be(1);
    }

    [FixedAvaloniaFact]
    public async Task Stopping_LeavesNoList()
    {
        var vm = await OpenAsync(HiddenContentPdf.Plain(400));
        await vm.HiddenReview.ReviewRedactionsCommand.Execute();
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
        vm.Sidebar.IsCopyHistorySidebarVisible = true;
        await vm.HiddenReview.ReviewRedactionsCommand.Execute();
        await vm.HiddenReview.ReviewHiddenContentCommand.Execute();
        vm.Sidebar.IsRedactionAuditOffered.Should().BeTrue("the switcher goes back to it");
        vm.Sidebar.ChosenSidebarPaneName.Should().Be("CopyHistory", "the next start must not open a check");

        await LoadAsync(vm, HiddenContentPdf.Plain());

        vm.Sidebar.IsRedactionAuditOffered.Should().BeFalse();
        vm.Sidebar.IsHiddenContentOffered.Should().BeFalse();
        vm.Sidebar.IsCopyHistorySidebarVisible.Should().BeTrue();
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
        await vm.HiddenReview.ReviewRedactionsCommand.Execute();
        await DoneAsync(vm);
        var pane = window.FindControl<RedactionAuditPaneView>("RedactionAuditPanel")!;

        (await UiWait.UntilAsync(() => Shown("“Jane Doe” (covered text)") != null, window)).Should().BeTrue();
        Shown("Recovered")!.Classes.Should().Contain("success", "read text has the same color on the page");
        Shown("Nothing recovered")!.Classes.Should().Contain("caption").And.NotContain("error");

        TextBlock? Shown(string text) => pane.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(t => t.IsEffectivelyVisible && t.Text == text);
    }

    // ── On the page ──────────────────────────────────────────────────

    /// <summary>
    /// A name under a box, and a gap with a box over it that is as wide as "Harper", which stands further down. Made up.
    /// </summary>
    private static byte[] ReadAndGuessed()
    {
        const double Width = 3.056 * 12;
        const double Start = 72 + 3.391 * 12;
        var pdf = new RawPdf();
        FormattableString content = $"BT /F1 12 Tf 72 740 Td (Jane Doe) Tj ET 0 g 71 737 52 14 re f\nBT /F1 12 Tf 72 700 Td [(Paid to ) {-Width * 1000 / 12:0.###} ( today, as agreed.)] TJ ET\n0 g {Start:0.###} 697 {Width:0.###} 12 re f\n{RawPdf.ShowText("Regards, Harper", 600)}";
        pdf.SetStream(5, "", FormattableString.Invariant(content));
        return pdf.Build();
    }

    [FixedAvaloniaFact]
    public async Task ReadText_IsShownInItsBox_OnlyWhenAsked()
    {
        var vm = await ReviewAsync(ReadAndGuessed());
        var pane = vm.RedactionAudit;
        pane.NotesOn(1).Should().BeEmpty("the document looks as it is until the reader asks");

        pane.ShowsReadText = true;

        pane.NotesOn(1).Should().ContainSingle().Which.Should().Match<PageMarkNote>(n =>
            n.Kind == PageMarkNoteKind.Read && n.Text == "Jane Doe" && n.ToolTip!.Contains("covered text"));
        await LoadAsync(vm, ReadAndGuessed());
        pane.ShowsReadText.Should().BeFalse("another document starts without it");
    }

    /// <summary>#3010: a white box can't be seen on the page.</summary>
    [FixedAvaloniaFact]
    public async Task AWhiteBox_IsOutlined_AndItsTextOnlyShownWhenAsked()
    {
        var pdf = new RawPdf();
        pdf.SetStream(5, "", "BT /F1 12 Tf 72 740 Td (Jane Doe) Tj ET 1 g 71 737 52 14 re f");
        var vm = await OpenAsync(pdf.Build());
        var window = new MainWindow { DataContext = vm, Width = 1300, Height = 900 };
        window.Styles.Add(new Fluent2Theme());
        _windows.Show(window);
        await vm.HiddenReview.ReviewRedactionsCommand.Execute();
        await DoneAsync(vm);
        var pane = vm.RedactionAudit;

        Boxes(vm).Should().ContainSingle().Which.Title.Should().Be("White box");
        pane.NotesOn(1).Should().ContainSingle().Which.Should().Match<PageMarkNote>(n =>
            n.Kind == PageMarkNoteKind.Outline && n.Text == "" && n.ToolTip == "White box");
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        (await UiWait.UntilAsync(() => viewer.GetVisualDescendants().OfType<MarkNoteLayer>().Any(l => l.Notes.Count == 1), window))
            .Should().BeTrue();

        pane.ShowsReadText = true;
        pane.NotesOn(1).Should().ContainSingle().Which.Kind.Should().Be(PageMarkNoteKind.Read);
    }

    [FixedAvaloniaFact]
    public async Task AGuess_NeverStandsInItsBox_UnlessItIsTriedThere()
    {
        var vm = await ReviewAsync(ReadAndGuessed());
        var pane = vm.RedactionAudit;
        pane.ShowsReadText = true;
        pane.MarksGuesses = true;

        var tag = pane.NotesOn(1).Single(n => n.Kind == PageMarkNoteKind.Tag);
        tag.Text.Should().Contain("fit").And.NotContain("Harper");
        pane.OpenNote(tag);
        var guesses = pane.SelectedGuesses!;
        guesses.Shown.Count.Should().BeLessThanOrEqualTo(RedactionGuessList.ShownFirst);
        var harper = guesses.Shown.Single(g => g.Word == "Harper");
        harper.Reasons.Should().Be("Fits the width");

        guesses.Chosen = harper;
        pane.NotesOn(1).Should().Contain(n => n.Kind == PageMarkNoteKind.Trial && n.Text == "Harper?");
        pane.NotesOn(1).Should().ContainSingle(n => n.Kind == PageMarkNoteKind.Read, "a guess never becomes read text");

        await guesses.PickCommand.Execute();
        guesses.Chosen = null;
        pane.NotesOn(1).Should().Contain(n => n.Kind == PageMarkNoteKind.Tag && n.Text == "Harper?");
        guesses.Chosen = harper;
        await guesses.RuleOutCommand.Execute();
        harper.IsPick.Should().BeFalse();
        harper.IsRuledOut.Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public async Task AWordBlackedOutInAScan_IsShownInItsBox()
    {
        var vm = await ReviewAsync(BlackedOutScanPdf.Build(rotation: 0, withBox: true));

        var box = Boxes(vm).Should().ContainSingle().Subject;
        box.Title.Should().Be("Dark box in the scanned picture");
        box.Text.Should().Be("\u201cHolloway\u201d (searchable text of the scan)");
        vm.RedactionAudit.ShowsReadText = true;
        vm.RedactionAudit.NotesOn(1).Should().ContainSingle().Which.Should().Match<PageMarkNote>(n =>
            n.Kind == PageMarkNoteKind.Read && n.Text == "Holloway");
    }

    [FixedAvaloniaFact]
    public async Task ATagOnThePage_OpensTheGuesses_AndGoesWithThePane()
    {
        var vm = await OpenAsync(ReadAndGuessed());
        var window = new MainWindow { DataContext = vm, Width = 1300, Height = 900 };
        window.Styles.Add(new Fluent2Theme());
        _windows.Show(window);
        await vm.HiddenReview.ReviewRedactionsCommand.Execute();
        await DoneAsync(vm);
        vm.RedactionAudit.ShowsReadText = true;
        vm.RedactionAudit.MarksGuesses = true;
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        (await UiWait.UntilAsync(() => Layer()?.Notes.Count == 2, window)).Should().BeTrue();

        var layer = Layer()!;
        var tag = layer.Notes.Single(n => n.Note.Kind == PageMarkNoteKind.Tag);
        tag.Target.Top.Should().Be(tag.Box.Bottom, "the box itself stays visible");
        var read = layer.Notes.Single(n => n.Note.Kind == PageMarkNoteKind.Read);
        (await UiWait.UntilAsync(() => layer.Page != null, window)).Should().BeTrue();
        layer.ColorsAt(read.Box).Should().Be(ReadTextColors.On(Colors.White), "the page around the box is white, not the box");
        var at = layer.TranslatePoint(tag.Target.Center, window)!.Value;
        window.MouseMove(at);
        ToolTip.GetTip(viewer).Should().Be("A guess: words that fit here. Nothing was read from the file.");
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);

        vm.RedactionAudit.SelectedGuesses.Should().NotBeNull();
        var pane = window.FindControl<RedactionAuditPaneView>("RedactionAuditPanel")!;
        pane.FindControl<Border>("RedactionGuessPanel")!.IsVisible.Should().BeTrue();

        vm.Sidebar.SelectSidebarPane(SidebarPane.Thumbnails);
        (await UiWait.UntilAsync(() => Layer()!.Notes.Count == 0, window)).Should().BeTrue();

        MarkNoteLayer? Layer() => viewer.GetVisualDescendants().OfType<MarkNoteLayer>().FirstOrDefault();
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
