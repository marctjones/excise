using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2030 (XFA Phase 3 S3): fill a dynamic XFA form in the GUI. Real forms only: IMM 5257e (encrypted
/// with an empty user password, certified) and the Ohio expense report, the forms #1824 lays out.
/// Every input is built by <see cref="FormFieldInputFactory"/>, the one place a field becomes an input
/// in both views, and reports to the view-model as the viewer does. The value goes through
/// <c>PdfField.SetValue</c> into the datasets and a re-layout (S2, #2029); the saved bytes are read by
/// qpdf (<c>--check</c>) and mutool's text, and reopened by excise.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class XfaGuiFillTests : IDisposable
{
    private const string FamilyName = "form1[0].Page1[0].PersonalDetails[0].Name[0].FamilyName[0]";
    private const string GivenName = "form1[0].Page1[0].PersonalDetails[0].Name[0].GivenName[0]";
    private const string AliasRadio = "form1[0].Page1[0].PersonalDetails[0].AliasName[0].AliasNameIndicator[0].AliasNameIndicator[0]";
    private const string BirthCountry = "form1[0].Page1[0].PersonalDetails[0].PlaceBirthCountry[0]";
    private const string Sex = "form1[0].Page1[0].PersonalDetails[0].Sex[0].Sex[0]";
    private const string FromDate = "form1[0].Page1[0].PersonalDetails[0].CurrentCOR[0].Row2[0].FromDate[0]";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-xfa-s3-{Guid.NewGuid():N}");

    public XfaGuiFillTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>IMM is certified: Save asks first (#1415), and the test says yes.</summary>
    private sealed class YesDialogs : IUserDialogService
    {
        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;
        public Task<bool> ShowConfirmAsync(string title, string message) => Task.FromResult(true);
    }

    /// <summary>What the viewer does with an input's report (PdfViewerControl's sink and MainWindow).</summary>
    private sealed class ViewModelSink : IFormFieldEditSink
    {
        private readonly MainWindowViewModel _vm;
        public ViewModelSink(MainWindowViewModel vm) => _vm = vm;
        public List<string> Rejections { get; } = new();
        public bool AdmitEdit() => _vm.FormFieldEditGate();
        public void EditStored(PdfField field, string? newValue, string? oldValue) => _vm.OnFormFieldEdited(field, newValue, oldValue);
        public void EditRejected(string fieldName, string message)
        {
            Rejections.Add(message);
            _vm.OnFormFieldEditRejected(fieldName, message);
        }
    }

    private static string Corpus(string name)
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "xfa-real", name);
        OracleTools.Require(path != null && File.Exists(path),
            $"xfa-real corpus (scripts/download-xfa-real-corpus.sh): test-pdfs/xfa-real/{name}");
        return path!;
    }

    private static Task<(MainWindowViewModel Vm, List<ToastService.ToastEventArgs> Toasts)> Open(string name)
        => OpenPath(Corpus(name));

    private static async Task<(MainWindowViewModel Vm, List<ToastService.ToastEventArgs> Toasts)> OpenPath(string path)
    {
        var toasts = new ToastService();
        var seen = new List<ToastService.ToastEventArgs>();
        toasts.ToastRequested += (_, e) => seen.Add(e);
        var vm = MainWindowViewModelTestFactory.Create(toastService: toasts, dialogService: new YesDialogs());
        await vm.LoadDocumentAsync(path);
        vm.IsXfaFormLaidOut.Should().BeTrue("fixture sanity: #1824 lays the form out");
        return (vm, seen);
    }

    private static PdfField Overlay(MainWindowViewModel vm, int page, string name)
        => MainWindowViewModel.OverlayFields(vm.PdfCoreDocument!.GetPage(page)).Single(f => f.FullName == name);

    /// <summary>The input the overlay builds for the field now (a fill replaced the old one).</summary>
    private static Control Input(MainWindowViewModel vm, IFormFieldEditSink sink, string name, int page = 1)
        => FormFieldInputFactory.Build(Overlay(vm, page, name), 200, 20, 0, sink)!;

    /// <summary>Type into the field's input in a window and press Enter, the way a user commits.</summary>
    private static async Task Type(MainWindowViewModel vm, IFormFieldEditSink sink, string name, string text)
        => await Commit(vm, (TextBox)Input(vm, sink, name), text);

    /// <summary>
    /// Type, then press Tab: the focus leaves the box, which commits it (IMM's name fields are
    /// multi-line, where Enter types a line break, as in Acrobat).
    /// </summary>
    private static async Task Commit(MainWindowViewModel vm, TextBox box, string text)
    {
        var next = new TextBox();
        var window = new Window { Width = 400, Height = 100, Content = new StackPanel { Children = { box, next } } };
        window.Show();
        try
        {
            box.Focus();
            box.Text = text;
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            next.IsKeyboardFocusWithin.Should().BeTrue("fixture sanity: Tab moved the focus on");
            await vm.FormFields.XfaRefresh;
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task Pick(MainWindowViewModel vm, IFormFieldEditSink sink, string name, string item)
    {
        var combo = (ComboBox)Input(vm, sink, name);
        combo.SelectedItem = item;
        await vm.FormFields.XfaRefresh;
    }

    /// <summary>Choose one button of a radio group, whose buttons are separate inputs.</summary>
    private static async Task Choose(MainWindowViewModel vm, IFormFieldEditSink sink, string name, string state, int page = 1)
    {
        var placement = FormFieldInputFactory.Placements(new[] { Overlay(vm, page, name) }, page).Single(p => p.Member?.State == state);
        var button = (RadioButton)FormFieldInputFactory.Build(placement, 20, 20, 0, sink)!;
        button.IsChecked = true;
        await vm.FormFields.XfaRefresh;
    }

    private static string? Value(PdfDocument document, string name) => document.GetAcroForm()!.FindField(name)!.Value;

    [FixedAvaloniaFact]
    public async Task Imm_NameRadioCountryDate_FilledThroughTheOverlay_SavesAndReopens()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var (vm, _) = await Open("imm5257e.pdf");
        var sink = new ViewModelSink(vm);

        await Type(vm, sink, FamilyName, "Hopper");
        // A second field after the first fill: the inputs are built on the replaced fields.
        await Type(vm, sink, GivenName, "Grace");
        await Choose(vm, sink, AliasRadio, "N");
        await Pick(vm, sink, BirthCountry, "Albania");
        await Pick(vm, sink, Sex, "F Female");
        await Type(vm, sink, FromDate, "2020-01-31");

        sink.Rejections.Should().BeEmpty();
        var document = vm.PdfCoreDocument!;
        Value(document, FamilyName).Should().Be("Hopper");
        Value(document, GivenName).Should().Be("Grace");
        Value(document, AliasRadio).Should().Be("N");
        Value(document, BirthCountry).Should().Be("081", "the form's own list stores Albania as 081");
        Value(document, Sex).Should().Be("Female", "the list's bindItems take the save value from the LOV's lic (valueRef)");
        Value(document, FromDate).Should().Be("2020-01-31");
        ((ComboBox)Input(vm, sink, BirthCountry)).SelectedItem.Should().Be("Albania",
            "the rebuilt input shows the stored export value by its display text");
        vm.FileState.HasUnsavedChanges.Should().BeTrue();

        var output = Path.Combine(_dir, "imm-filled.pdf");
        await vm.SaveFileAsAsync(output);

        var check = QpdfReferenceTool.Check(output, password: "");
        check.Should().NotBeNull();
        check!.Value.Success.Should().BeTrue(check.Value.Output);
        var text = MutoolTextExtractor.ExtractPage(output, 1, password: "");
        text.Should().Contain("Hopper").And.Contain("Grace").And.Contain("Albania").And.Contain("2020-01-31");

        // Reopen in excise: the S2 reader lays the saved form out from its datasets.
        var (reopened, _) = await OpenPath(output);
        var again = reopened.PdfCoreDocument!;
        Value(again, FamilyName).Should().Be("Hopper");
        Value(again, BirthCountry).Should().Be("081");
        Value(again, Sex).Should().Be("Female");
        Value(again, FromDate).Should().Be("2020-01-31");
        reopened.XfaNoticeMessage.Should().NotContain(XfaNoticeViewModel.SavedCopyXfaNoticeSentence,
            "a form excise saved reopens fillable (#2031)");
        MainWindowViewModel.OverlayFields(again.GetPage(1))
            .Should().Contain(f => f.FullName == FamilyName, "#2031: the reopened copy is filled like the original");

        // #2031: a second round on the reopened copy, saved and checked again.
        var sinkAgain = new ViewModelSink(reopened);
        await Type(reopened, sinkAgain, FamilyName, "Lovelace");
        sinkAgain.Rejections.Should().BeEmpty();
        Value(reopened.PdfCoreDocument!, FamilyName).Should().Be("Lovelace");
        Value(reopened.PdfCoreDocument!, BirthCountry).Should().Be("081", "the other values stay");
        var second = Path.Combine(_dir, "imm-filled-twice.pdf");
        await reopened.SaveFileAsAsync(second);
        var secondCheck = QpdfReferenceTool.Check(second, password: "");
        secondCheck.Should().NotBeNull();
        secondCheck!.Value.Success.Should().BeTrue(secondCheck.Value.Output);
        MutoolTextExtractor.ExtractPage(second, 1, password: "").Should().Contain("Lovelace").And.NotContain("Hopper");
    }

    [FixedAvaloniaFact]
    public async Task Imm_Undo_PutsTheOldValueBack_ThroughTheReplacedField()
    {
        var (vm, _) = await Open("imm5257e.pdf");
        var sink = new ViewModelSink(vm);
        await Type(vm, sink, FamilyName, "Hopper");
        await Pick(vm, sink, BirthCountry, "Albania");

        await vm.UndoCommand.Execute();
        Value(vm.PdfCoreDocument!, BirthCountry).Should().BeNullOrEmpty("undo cleared the country again");
        Value(vm.PdfCoreDocument!, FamilyName).Should().Be("Hopper");

        await vm.UndoCommand.Execute();
        Value(vm.PdfCoreDocument!, FamilyName).Should().BeNullOrEmpty();
        vm.FileState.HasUnsavedChanges.Should().BeFalse();

        await vm.RedoCommand.Execute();
        Value(vm.PdfCoreDocument!, FamilyName).Should().Be("Hopper",
            "redo sets the field the latest layout generated, found by its SOM path");
        sink.Rejections.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task Imm_ReadOnlyField_IsDisabled_AndSaysWhy_EditableOneShowsItsHints()
    {
        var (vm, _) = await Open("imm5257e.pdf");
        var sink = new ViewModelSink(vm);

        var readOnly = MainWindowViewModel.OverlayFields(vm.PdfCoreDocument!.GetPage(1)).First(f => f.XfaEditInfo is { Editable: false });
        var input = FormFieldInputFactory.Build(readOnly, 200, 20, 0, sink)!;
        input.IsEnabled.Should().BeFalse();
        ToolTip.GetShowOnDisabled(input).Should().BeTrue("a disabled input's reason must still be readable");
        ((string)ToolTip.GetTip(input)!).Should().Contain("Read-only: ");

        ((string)ToolTip.GetTip(Input(vm, sink, FamilyName))!).Should().Contain("Required.", "IMM's nullTest=\"error\"");
        ((string)ToolTip.GetTip(Input(vm, sink, FromDate))!).Should().Contain("A date: YYYY-MM-DD.");
    }

    [FixedAvaloniaFact]
    public async Task Imm_ClearingARequiredField_WarnsAndNeverBlocksTheSave()
    {
        var (vm, toasts) = await Open("imm5257e.pdf");
        var sink = new ViewModelSink(vm);
        await Type(vm, sink, FamilyName, "Hopper");
        toasts.Should().NotContain(t => t.Severity == ToastService.ToastSeverity.Warning && t.Message.Contains("Family name"));

        await Type(vm, sink, FamilyName, "");
        toasts.Should().ContainSingle(t => t.Severity == ToastService.ToastSeverity.Warning && t.Message.Contains("Family name"),
            "nullTest=\"error\" (XFA 3.3 p384) is reported, as a warning");
        Value(vm.PdfCoreDocument!, FamilyName).Should().BeNullOrEmpty("the value is kept: hints never refuse");

        var output = Path.Combine(_dir, "imm-empty.pdf");
        await vm.SaveFileAsAsync(output);
        File.Exists(output).Should().BeTrue("a failed validation never blocks a save");
    }

    [FixedAvaloniaFact]
    public async Task Ohio_NumberAndCounty_FilledThroughTheOverlay_SavesAndReopens()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var (vm, _) = await Open("ohio-expense-report.pdf");
        var sink = new ViewModelSink(vm);
        var document = vm.PdfCoreDocument!;

        const string County = "ElectCollect[0].CountyName[0]";
        await Pick(vm, sink, County, "Ashland");
        var countyPage = Enumerable.Range(1, vm.TotalPages)
            .First(p => MainWindowViewModel.OverlayFields(vm.PdfCoreDocument!.GetPage(p)).Any(f => f.FullName.EndsWith(County, StringComparison.Ordinal)));
        // A number field with a format picture (num.currency{}) and no bind picture: stored as typed.
        var number = Enumerable.Range(1, vm.TotalPages)
            .SelectMany(p => MainWindowViewModel.OverlayFields(vm.PdfCoreDocument!.GetPage(p)).Select(f => (Page: p, Field: f)))
            .First(x => x.Field.FullName.EndsWith(FilingFees, StringComparison.Ordinal));
        await Commit(vm, (TextBox)FormFieldInputFactory.Build(number.Field, 200, 20, 0, sink)!, "12.5");

        sink.Rejections.Should().BeEmpty();
        Value(vm.PdfCoreDocument!, County).Should().Be("Ashland");
        Value(vm.PdfCoreDocument!, number.Field.FullName).Should().Be("12.5");

        var output = Path.Combine(_dir, "ohio-filled.pdf");
        await vm.SaveFileAsAsync(output);
        var check = QpdfReferenceTool.Check(output);
        check.Should().NotBeNull();
        check!.Value.Success.Should().BeTrue(check.Value.Output);
        MutoolTextExtractor.ExtractPage(output, countyPage).Should().Contain("Ashland");
        MutoolTextExtractor.ExtractPage(output, number.Page).Should().Contain("$12.50", "the page draws the format picture's text");

        var (reopened, _) = await OpenPath(output);
        Value(reopened.PdfCoreDocument!, County).Should().Be("Ashland");
        Value(reopened.PdfCoreDocument!, number.Field.FullName).Should().Be("12.5");
    }

    private const string FilingFees = "Filing_Fees_Primary[0]";

    /// <summary>
    /// #2033: an input shows what the page draws, the value through the field's format picture, until it
    /// has the focus; then it shows the stored value, which is what a fill takes back. Ohio's computed
    /// totals (read-only, num.currency{}) show "$0.00", never the stored "0.00000000".
    /// </summary>
    [FixedAvaloniaFact]
    public async Task Ohio_TheInputShowsTheFormattedText_AndTheStoredValueWhileFocused()
    {
        var (vm, _) = await Open("ohio-expense-report.pdf");
        var sink = new ViewModelSink(vm);
        var fields = Enumerable.Range(1, vm.TotalPages)
            .SelectMany(p => MainWindowViewModel.OverlayFields(vm.PdfCoreDocument!.GetPage(p)))
            .ToList();
        var fee = fields.First(f => f.FullName.EndsWith(FilingFees, StringComparison.Ordinal));
        await Commit(vm, (TextBox)FormFieldInputFactory.Build(fee, 200, 20, 0, sink)!, "1234.5");
        sink.Rejections.Should().BeEmpty();

        var feeName = fee.FullName;
        fee = Enumerable.Range(1, vm.TotalPages)
            .SelectMany(p => MainWindowViewModel.OverlayFields(vm.PdfCoreDocument!.GetPage(p)))
            .First(f => f.FullName == feeName);
        fee.Value.Should().Be("1234.5", "the field keeps the canonical value");
        var box = (TextBox)FormFieldInputFactory.Build(fee, 200, 20, 0, sink)!;
        box.Text.Should().Be("$1,234.50");

        var next = new TextBox();
        var window = new Window { Width = 400, Height = 100, Content = new StackPanel { Children = { box, next } } };
        window.Show();
        try
        {
            box.Focus();
            box.Text.Should().Be("1234.5", "while editing, the input holds the stored value");
            next.Focus();
            box.Text.Should().Be("$1,234.50", "nothing changed, so leaving shows the formatted text again");
        }
        finally
        {
            window.Close();
        }
        sink.Rejections.Should().BeEmpty();

        var total = fields.First(f => f.FieldType == PdfFieldType.Text && f.Value == "0.00000000");
        var totalBox = (TextBox)FormFieldInputFactory.Build(total, 200, 20, 0, sink)!;
        totalBox.Text.Should().Be("$0.00");
        totalBox.IsEnabled.Should().BeFalse("the totals are protected, so their input only shows");
    }

    /// <summary>
    /// The window, in either view (continuous is the default): Tab out of the (multiline) family
    /// name, or Enter in a single-line field, commits it; the fill rebuilds the page's inputs on the
    /// replaced fields, and the focus is given back to the new input of the field that had it: the
    /// next field after a Tab, the same field after Enter (#2030: it would otherwise land nowhere).
    /// </summary>
    [FixedAvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Window_CommitRebuildsTheInputs_AndTheFocusStaysWhereTheKeyPutIt(bool continuous, bool enter)
    {
        var (vm, _) = await Open("imm5257e.pdf");
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            vm.ApplyContinuousScrollPreference(continuous);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;

            IEnumerable<TextBox> Boxes() => viewer.GetVisualDescendants().OfType<TextBox>()
                .Where(c => c.Tag is PdfField && c.IsEffectivelyVisible && c.Bounds.Width > 0);
            TextBox? Box(string name) => Boxes().FirstOrDefault(c => ((PdfField)c.Tag!).FullName == name);
            for (int i = 0; i < 100 && Box(FamilyName) == null; i++)
            {
                await Task.Delay(50);
                window.UpdateLayout();
            }

            // Enter: the topmost editable single-line text field on screen, with a value its hints accept.
            var target = enter
                ? Boxes().Where(c => c.IsEnabled && !((PdfField)c.Tag!).IsMultiline)
                    .OrderBy(c => c.TranslatePoint(default, window)!.Value.Y)
                    .Select(c => ((PdfField)c.Tag!).FullName).First()
                : FamilyName;
            var before = Box(target)!;
            before.Should().NotBeNull("fixture sanity: the box is on screen");
            var hints = ((PdfField)before.Tag!).XfaEditInfo!.Hints;
            var text = hints.Any(h => h.StartsWith("A date", StringComparison.Ordinal)) ? "2020-01-31"
                : hints.Any(h => h.StartsWith("A number", StringComparison.Ordinal) || h.StartsWith("A whole", StringComparison.Ordinal)) ? "12"
                : "Hopper";
            var center = before.TranslatePoint(new Point(before.Bounds.Width / 2, before.Bounds.Height / 2), window);
            window.MouseDown(center!.Value, MouseButton.Left);
            window.MouseUp(center.Value, MouseButton.Left);
            before.IsKeyboardFocusWithin.Should().BeTrue("fixture sanity: the click gave the box the focus");
            before.Text = text;
            window.KeyPressQwerty(enter ? PhysicalKey.Enter : PhysicalKey.Tab, RawInputModifiers.None);
            await vm.FormFields.XfaRefresh;
            Value(vm.PdfCoreDocument!, target).Should().Be(text, enter ? "Enter in a single-line box committed it" : "Tab out of the box committed it");
            for (int i = 0; i < 100 && (Box(target) is not { } b || ReferenceEquals(b, before)
                     || !viewer.GetVisualDescendants().OfType<TextBox>().Any(t => t.IsKeyboardFocusWithin)); i++)
            {
                await Task.Delay(50);
                window.UpdateLayout();
            }

            var after = Box(target)!;
            after.Should().NotBeSameAs(before, "the fill replaced the field, so its input was rebuilt");
            after.Text.Should().Be(text);
            var focused = viewer.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(c => c.IsKeyboardFocusWithin);
            focused.Should().NotBeNull("the rebuild gave the focus back");
            ((PdfField)focused!.Tag!).FullName.Should().Be(enter ? target : GivenName,
                enter ? "Enter commits in place" : "top to bottom, then left to right: the given name follows the family name");
        }
        finally
        {
            window.Close();
        }
    }
}
