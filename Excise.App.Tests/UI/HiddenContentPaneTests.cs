using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Themes.Fluent2;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>The Hidden Content pane (#2687) and its Save Cleaned Copy (#2688), through the window's view-model.</summary>
[Collection("AvaloniaTests")]
public sealed class HiddenContentPaneTests : IDisposable
{
    private readonly ShownWindowTracker _windows = new();
    private readonly RecordingFilePicker _picker = new();
    private readonly RecordingDialogs _dialogs = new();
    private readonly string _tempDir = Directory.CreateTempSubdirectory("excise-hidden-").FullName;

    public void Dispose()
    {
        _windows.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best effort */ }
    }

    private string Write(byte[] pdf, string name = "agreement.pdf")
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllBytes(path, pdf);
        return path;
    }

    private async Task<MainWindowViewModel> OpenAsync(byte[]? pdf = null)
    {
        var vm = MainWindowViewModelTestFactory.Create(filePicker: _picker, dialogService: _dialogs);
        await vm.LoadDocumentAsync(Write(pdf ?? HiddenContentPdf.Build()));
        return vm;
    }

    private async Task<MainWindowViewModel> ReviewAsync(byte[]? pdf = null)
    {
        var vm = await OpenAsync(pdf);
        await vm.HiddenReview.ReviewHiddenContentCommand.Execute();
        await DoneAsync(vm);
        return vm;
    }

    private static async Task DoneAsync(MainWindowViewModel vm) =>
        (await UiWait.UntilAsync(() => !vm.HiddenContent.IsBusy)).Should().BeTrue("the work ends");

    private static IEnumerable<HiddenContentFindingRow> Findings(MainWindowViewModel vm) =>
        vm.HiddenContent.Rows.OfType<HiddenContentFindingRow>();

    private static HiddenContentKindRow Kind(MainWindowViewModel vm, HiddenContentChoice? choice) =>
        vm.HiddenContent.Rows.OfType<HiddenContentKindRow>().Single(r => r.Choice == choice);

    [FixedAvaloniaFact]
    public async Task Nothing_IsChecked_UntilTheMenuItemIsChosen()
    {
        var vm = await OpenAsync();
        vm.HiddenContent.HasResult.Should().BeFalse();
        vm.Sidebar.IsHiddenContentOffered.Should().BeFalse();

        await vm.HiddenReview.ReviewHiddenContentCommand.Execute();

        vm.Sidebar.IsHiddenContentSidebarVisible.Should().BeTrue();
        await DoneAsync(vm);
        vm.HiddenContent.HasResult.Should().BeTrue();
        vm.HiddenContent.IsOutOfDate.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task TheList_HasEveryGroup_WithCountsAndFirstTicks()
    {
        var vm = await ReviewAsync();

        vm.HiddenContent.Rows.OfType<HiddenContentKindRow>().Select(r => (r.GroupTitle, r.Title, r.Count, r.IsTicked)).Should().Equal(
            ("Text you cannot see", "Covered text", 1, false),
            (null, "Text in the background color", 1, true),
            (null, "Invisible text", 1, true),
            ("Hidden fields and annotations", "Hidden fields", 2, true),
            (null, "Fields shown only in print", 1, false),
            (null, "Hidden annotations", 2, true),
            ("Layers not shown", "Layers that are off", 1, true),
            (null, "Layers shown only in print", 1, false),
            ("Outside the visible page", "Text", 1, true),
            ("In the file, not on a page", "Attachments", 1, true),
            (null, "Scripts", 1, true),
            (null, "Document details", 2, true));
        vm.HiddenContent.CountText.Should().Be("15");
        Kind(vm, null).IsRemovable.Should().BeFalse("covered text is marked for redaction instead");
    }

    [FixedAvaloniaFact]
    public async Task Fields_ShowNameValuePageAndReason_AndNoPassword()
    {
        var vm = await ReviewAsync();

        Findings(vm).Where(r => r.Kind == HiddenContentKind.HiddenField)
            .Select(r => (r.Name, r.Text, r.PageText, r.Explanation)).Should().BeEquivalentTo(new[]
            {
                ("margin", "42 percent", "Page 1", "Hidden, on screen and on paper."),
                ("Pin", "Password, not shown", "Page 1", "Hidden, on screen and on paper."),
                ("payroll", "880112", "Page 1", "Not shown on screen, only on paper."),
            });
    }

    [FixedAvaloniaFact]
    public async Task ADynamicXfaForm_ListsItsHiddenFields_WithoutAPage()
    {
        static string Field(string name, string presence) =>
            $"<field name=\"{name}\" presence=\"{presence}\" w=\"2in\" h=\"0.3in\"><ui><textEdit/></ui><value><text>v-{name}</text></value></field>";
        var vm = await ReviewAsync(XfaTestForms.BuildPdf(XfaTestForms.Template(
            Field("Shown", "visible") + Field("A", "hidden") + Field("B", "invisible") + Field("C", "inactive"))));

        var fields = Findings(vm).Where(r => r.Kind == HiddenContentKind.HiddenField).ToList();
        fields.Select(r => (r.Text, r.Explanation)).Should().BeEquivalentTo(new[]
        {
            ("v-A", "Hidden by the form."),
            ("v-B", "Set to be invisible by the form, which leaves its space empty."),
            ("v-C", "Turned off by the form."),
        });
        fields.Should().OnlyContain(r => r.PageText.Length == 0);
        vm.HiddenContent.Selected = fields[0];
        vm.MarkedHiddenContentArea.Should().BeNull();
    }

    [FixedAvaloniaFact]
    public async Task ChoosingAFinding_GoesToItsPage_AndMarksThePlace()
    {
        var vm = await ReviewAsync();
        PdfPageRect? revealed = null;
        vm.HiddenContent.RevealRequested += (_, area) => revealed = area;

        vm.HiddenContent.Selected = Findings(vm).Single(r => r.Name == "Draft notes");

        vm.CurrentPageIndex.Should().Be(1);
        revealed!.Value.PageNumber.Should().Be(2);
        vm.MarkedHiddenContentArea.Should().Be(revealed);

        vm.Sidebar.SelectSidebarPane(SidebarPane.Thumbnails);
        vm.MarkedHiddenContentArea.Should().BeNull("a closed pane marks nothing");
    }

    [FixedAvaloniaFact]
    public async Task Next_GoesThroughThePlacesOfAFinding()
    {
        var vm = await ReviewAsync(HiddenContentPdf.Plain(3));
        var row = new HiddenContentFindingRow(new HiddenContentFinding(HiddenContentKind.InvisibleText, "Set to be invisible.")
        {
            Text = "same",
            Places = [new(1, new PdfRectangle(1, 1, 2, 2)), new(3, null)],
        });

        vm.HiddenContent.Selected = row;
        vm.HiddenContent.PlaceText.Should().Be("Page 1, place 1 of 2");
        await vm.HiddenContent.NextPlaceCommand.Execute();
        vm.CurrentPageIndex.Should().Be(2);
        vm.HiddenContent.SelectedArea.Should().BeNull("this place has no size to outline");
        await vm.HiddenContent.NextPlaceCommand.Execute();
        vm.CurrentPageIndex.Should().Be(0);
    }

    [FixedAvaloniaFact]
    public async Task AScan_ShowsItsHiddenWords_AndWhichOfThemLieOnABlankPlace()
    {
        var vm = await OpenAsync(HiddenContentPdf.Scan());
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1200, Height = 900 });
        await vm.HiddenReview.ReviewHiddenContentCommand.Execute();
        await DoneAsync(vm);

        vm.HiddenContent.Rows.OfType<HiddenContentKindRow>().Select(r => (r.GroupTitle, r.Title, r.Count, r.IsTicked)).Should().Equal(
            ("Text you cannot see", "Searchable text of scans", 1, false),
            (null, "Scan text on a blank place", 1, false),
            ("Pictures you cannot see", "Fully transparent pictures", 1, true));
        var blank = Findings(vm).Single(r => r.Kind == HiddenContentKind.ScanTextOnBlank);
        (blank.Text, blank.PageText, blank.CanMark).Should().Be(("approve this application", "2 pages", true));

        var box = window.FindControl<HiddenContentPaneView>("HiddenContentPanel")!.FindControl<TextBox>("HiddenWordsBox")!;
        vm.HiddenContent.Selected = blank;
        box.IsVisible.Should().BeFalse("the row has all its words");
        vm.HiddenContent.Selected = Findings(vm).Single(r => r.Kind == HiddenContentKind.ScanTextLayer);
        box.IsVisible.Should().BeTrue();
        box.Text.Should().Be("Dear Ms Example\napprove this application");
        vm.HiddenContent.PlaceWordsTitle.Should().Be("Hidden words of page 1");
        await vm.HiddenContent.NextPlaceCommand.Execute();
        box.Text.Should().Be("Yours sincerely\napprove this application");
    }

    [FixedAvaloniaFact]
    public async Task CoveredText_CanBeMarked_AndRedactingRemovesIt()
    {
        var vm = await ReviewAsync();
        vm.HiddenContent.Selected = Findings(vm).Single(r => r.Kind == HiddenContentKind.CoveredText);
        vm.HiddenContent.CanMark.Should().BeTrue();

        await vm.HiddenContent.MarkCommand.Execute();
        await vm.HiddenContent.MarkAllCoveredCommand.Execute();

        vm.RedactionWorkflow.PendingRedactions.Should().ContainSingle("the same place is not marked twice")
            .Which.PreviewText.Should().Contain("Jane Doe");
        vm.FileState.PendingRedactionsCount.Should().Be(1);
        vm.HiddenContent.IsOutOfDate.Should().BeFalse("a mark changes nothing in the document");

        // The cleaned copy asks about marks, and takes them out.
        _dialogs.Decision = MarkedAreasDecision.Redact;
        var output = Path.Combine(_tempDir, "out.pdf");
        _picker.WillSave(output);
        await vm.HiddenContent.SaveCleanedCopyAsync();
        Holds(output, "Jane Doe").Should().BeFalse();
        Holds(output, "Services Agreement").Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public async Task AnEdit_MakesTheListOutOfDate_AndCheckingAgainFindsIt()
    {
        var vm = await ReviewAsync();
        Kind(vm, HiddenContentChoice.Scripts).IsTicked = false;
        vm.HiddenContent.Selected = Findings(vm).First();

        await vm.PageOrganization.RemovePagesCommand.Execute();

        vm.HiddenContent.IsOutOfDate.Should().BeTrue();
        vm.HiddenContent.CanMark.Should().BeFalse("its places may have moved");
        await vm.HiddenReview.ReviewHiddenContentCommand.Execute();
        await DoneAsync(vm);
        vm.HiddenContent.IsOutOfDate.Should().BeFalse();
        Findings(vm).Should().NotContain(r => r.Kind == HiddenContentKind.CoveredText);
        Kind(vm, HiddenContentChoice.Scripts).IsTicked.Should().BeFalse("the user's choice is kept");
    }

    [FixedAvaloniaFact]
    public async Task SaveCleanedCopy_RemovesWhatIsTicked_AndLeavesTheDocumentAlone()
    {
        var vm = await ReviewAsync();
        var path = vm.FilePath!;
        var original = File.ReadAllBytes(path);
        var output = Path.Combine(_tempDir, "out.pdf");
        _picker.WillSave(output);
        Kind(vm, HiddenContentChoice.InvisibleText).IsTicked = false;

        await vm.HiddenContent.SaveCleanedCopyAsync();

        _picker.LastSaveRequest!.SuggestedFileName.Should().Be("agreement_cleaned.pdf");
        foreach (var gone in new[] { "Discount up to", "42 percent", "4711", "raise this", "Legal has not approved", "ask about the penalty", "Ann Example", "app.alert" })
            Holds(output, gone).Should().BeFalse($"\"{gone}\" was ticked");
        foreach (var kept in new[] { "Services Agreement", "internal reference", "880112", "Printed copy", "Jane Doe", "NW-2041" })
            Holds(output, kept).Should().BeTrue($"\"{kept}\" was not");
        File.ReadAllBytes(path).Should().Equal(original);
        vm.FilePath.Should().Be(path);
        vm.FileState.HasUnsavedChanges.Should().BeFalse();

        var message = _dialogs.Messages.Should().ContainSingle().Subject;
        message.Should().Contain("Removed:").And.Contain("Hidden fields: 2").And.Contain("Text outside the visible page: 1")
            .And.Contain("Covered text: 1 (mark it for redaction to remove it)").And.Contain("Invisible text: 1")
            .And.Contain("Text inside pictures was not checked.");
        message.Should().NotContainEquivalentOf("clean ");
    }

    [FixedAvaloniaFact]
    public async Task SaveCleanedCopy_NeverGoesOverTheOpenFile()
    {
        var vm = await ReviewAsync();
        var original = File.ReadAllBytes(vm.FilePath!);
        _picker.WillSave(vm.FilePath!).WillSave(null);

        await vm.HiddenContent.SaveCleanedCopyAsync();

        File.ReadAllBytes(vm.FilePath!).Should().Equal(original);
        _dialogs.Messages.Should().ContainSingle().Which.Should().Contain("the document you have open");
    }

    [FixedAvaloniaFact]
    public async Task Stopping_LeavesNoListAndNoFile()
    {
        var vm = await OpenAsync(HiddenContentPdf.Plain(400));
        await vm.HiddenReview.ReviewHiddenContentCommand.Execute();
        vm.HiddenContent.IsBusy.Should().BeTrue();
        await vm.HiddenContent.StopCommand.Execute();
        await DoneAsync(vm);
        vm.HiddenContent.HasResult.Should().BeFalse();
        vm.HiddenContent.WasStopped.Should().BeTrue();

        vm = await ReviewAsync();
        _picker.WillSave(Path.Combine(_tempDir, "out.pdf"));
        var saving = vm.HiddenContent.SaveCleanedCopyAsync();
        await vm.HiddenContent.StopCommand.Execute();
        await saving;
        Directory.GetFiles(_tempDir).Should().ContainSingle("only the document is there");
        vm.HiddenContent.HasFindings.Should().BeTrue("the list is still good");
    }

    [FixedAvaloniaFact]
    public async Task ClosingTheDocument_TakesThePaneAway_AndBringsBackTheOneBefore()
    {
        var vm = await OpenAsync();
        vm.Sidebar.IsCopyHistorySidebarVisible = true;
        await vm.HiddenReview.ReviewHiddenContentCommand.Execute();
        vm.Sidebar.ChosenSidebarPaneName.Should().Be("CopyHistory", "the next start must not open this pane");

        await vm.LoadDocumentAsync(Write(HiddenContentPdf.Plain(), "other.pdf"));

        vm.Sidebar.IsHiddenContentOffered.Should().BeFalse();
        vm.Sidebar.IsCopyHistorySidebarVisible.Should().BeTrue();
        vm.HiddenContent.IsBusy.Should().BeFalse();
        vm.HiddenContent.HasFindings.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task ThePane_SaysWhenNothingWasFound_AndWhatIsNotChecked()
    {
        var vm = await OpenAsync(HiddenContentPdf.Plain());
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1200, Height = 800 });
        window.FindControl<MenuItem>("ReviewHiddenContentMenuItem")!.Command!.Execute(null);
        await DoneAsync(vm);

        var pane = window.FindControl<HiddenContentPaneView>("HiddenContentPanel")!;
        pane.IsVisible.Should().BeTrue();
        pane.FindControl<TextBlock>("HiddenContentNone")!.IsVisible.Should().BeTrue();
        pane.FindControl<TextBlock>("HiddenContentLimit")!.Text.Should().Be(
            "Text inside pictures is not checked. Neither is text in a tiling pattern, a soft mask or a Type 3 font.");
        pane.FindControl<ListBox>("HiddenContentList")!.IsVisible.Should().BeFalse();
        pane.FindControl<Button>("SaveCleanedCopyButton")!.IsEffectivelyVisible.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task ThePanesCheckBoxes_DecideWhatIsRemoved()
    {
        var vm = await OpenAsync();
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 1400 };
        window.Styles.Add(new Fluent2Theme()); // rows need the theme's list box
        _windows.Show(window); // before the review: opening the window sets up the sidebar
        await vm.HiddenReview.ReviewHiddenContentCommand.Execute();
        await DoneAsync(vm);
        var pane = window.FindControl<HiddenContentPaneView>("HiddenContentPanel")!;
        (await UiWait.UntilAsync(() => pane.GetVisualDescendants().OfType<CheckBox>().Any(c => c.IsEffectivelyVisible), window))
            .Should().BeTrue();

        var box = pane.GetVisualDescendants().OfType<CheckBox>()
            .Single(c => (c.DataContext as HiddenContentKindRow)?.Choice == HiddenContentChoice.InvisibleText);
        box.IsChecked = false;
        Kind(vm, HiddenContentChoice.InvisibleText).IsTicked.Should().BeFalse();

        foreach (var row in vm.HiddenContent.Rows.OfType<HiddenContentKindRow>())
            row.IsTicked = false;
        pane.FindControl<Button>("SaveCleanedCopyButton")!.IsEnabled.Should().BeFalse("nothing is ticked");

        vm.HiddenContent.Selected = Kind(vm, HiddenContentChoice.Scripts);
        await vm.HiddenContent.ToggleSelectedCommand.Execute();
        pane.FindControl<Button>("SaveCleanedCopyButton")!.IsEnabled.Should().BeTrue();
    }

    private static bool Holds(string path, string term) => SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(path), term).Count > 0;

    private sealed class RecordingDialogs : IUserDialogService
    {
        public List<string> Messages { get; } = [];

        public MarkedAreasDecision Decision { get; set; } = MarkedAreasDecision.Keep;

        public Task ShowMessageAsync(string title, string message)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }

        public Task<MarkedAreasDecision> AskAboutMarkedAreasAsync(string title, string message) => Task.FromResult(Decision);
    }
}
