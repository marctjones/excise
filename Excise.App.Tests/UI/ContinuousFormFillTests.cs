using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// AcroForm fill in the CONTINUOUS view, the app's default (#1807).
///
/// Every earlier form test read the single-page <c>FormFieldsLayer</c> canvas, which the
/// ViewModel fills whether or not that canvas is on screen, and none set a view mode. So
/// they passed for as long as the default view showed a form as a plain page and took no
/// input at all. These tests read the VISIBLE continuous tree, in the view a new user gets,
/// and drive it with real pointer and keyboard events. The save is checked with mutool, which
/// is not excise, because excise reading back its own write cannot catch a value that was
/// never stored.
/// </summary>
[Collection("AvaloniaTests")]
public class ContinuousFormFillTests
{

    private static string WriteFormPdf(int pages)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-contform-{Guid.NewGuid():N}.pdf");
        using var doc = PdfDocument.CreateNew();
        for (var p = 1; p <= pages; p++)
        {
            doc.Pages.AddBlank();
            doc.AddTextField(p, new PdfRectangle(72, 600, 300, 624), $"name{p}");
        }
        doc.Save(path);
        return path;
    }

    private static System.Collections.Generic.List<T> ContinuousFieldInputs<T>(PdfViewerControl viewer) where T : Control =>
        viewer.GetVisualDescendants().OfType<T>()
            .Where(t => t.Classes.Contains("continuous-form-field") && t.IsEffectivelyVisible)
            .ToList();

    internal static Task<T> WaitForFieldOnPageAsync<T>(
        MainWindow window, PdfViewerControl viewer, string fieldName) where T : Control =>
        WaitForFieldInputAsync<T>(window, viewer, fieldName,
            t => (t.Tag as Excise.Core.Document.PdfField)?.FullName is { } name && name.Contains(fieldName, StringComparison.Ordinal));

    private static async Task<T> WaitForFieldInputAsync<T>(
        MainWindow window, PdfViewerControl viewer, string what, Func<T, bool> match) where T : Control
    {
        T? found = null;
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && found == null)
        {
            window.UpdateLayout();
            found = ContinuousFieldInputs<T>(viewer).FirstOrDefault(t => match(t) && t.Bounds.Height > 0);
            if (found == null) await Task.Delay(100);
        }
        found.Should().NotBeNull(
            $"the continuous view must show a fillable input for '{what}' (it showed none " +
            "before #1807: a form opened in the default view looked like a plain page)");
        return found!;
    }

    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task TypingIntoAFieldInTheDefaultView_IsStored_AndSurvivesSave()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var path = WriteFormPdf(pages: 2);
        var saved = Path.Combine(Path.GetTempPath(), $"excise-contform-out-{Guid.NewGuid():N}.pdf");
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            await Task.Delay(200);

            await vm.LoadDocumentAsync(path);
            // The DEFAULT view: no explicit ViewMode assignment, so this test cannot
            // quietly run in single-page view, which is what hid #1807.
            vm.ViewMode.Should().Be(PdfViewMode.Continuous, "continuous scroll is the default view");

            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            var edits = new System.Collections.Generic.List<(string Name, string? Value, int Page)>();
            viewer.FormFieldEdited += (_, e) => edits.Add((e.Field.FullName, e.NewValue, e.PageNumber));

            // A field on page 1, then one on page 2: several pages are fillable at once, and
            // the edit event must name the field's own page, not the scroll anchor.
            foreach (var (name, typed, page) in new[] { ("name1", "Alpha1", 1), ("name2", "Bravo2", 2) })
            {
                vm.CurrentPageIndex = page - 1;
                var box = await WaitForFieldOnPageAsync<TextBox>(window, viewer, name);

                var centre = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window);
                centre.Should().NotBeNull();
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    window.MouseDown(centre!.Value, MouseButton.Left);
                    window.MouseUp(centre.Value, MouseButton.Left);
                });
                box.IsFocused.Should().BeTrue(
                    "a real click on a continuous-view field must give it focus; the viewer's " +
                    "root pointer handler must not start a selection drag over it");

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    window.KeyTextInput(typed);
                    window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                });
                await Task.Delay(100);

                vm.PdfCoreDocument!.GetAcroForm()!.FindField(name)!.Value.Should().Be(typed);
                edits.Should().Contain(e => e.Name == name && e.Value == typed && e.Page == page);
            }

            vm.FileState.HasUnsavedChanges.Should().BeTrue("filling a field must dirty the document");
            await vm.SaveFileAsAsync(saved);

            using (var reopened = PdfDocument.Open(saved))
            {
                reopened.GetAcroForm()!.FindField("name1")!.Value.Should().Be("Alpha1");
                reopened.GetAcroForm()!.FindField("name2")!.Value.Should().Be("Bravo2");
            }

            // The independent read: mutool draws each field's appearance as page text.
            MutoolTextExtractor.ExtractPage(saved, 1).Should().Contain("Alpha1");
            MutoolTextExtractor.ExtractPage(saved, 2).Should().Contain("Bravo2");
        }
        finally
        {
            try { File.Delete(path); } catch { }
            try { File.Delete(saved); } catch { }
        }
    }

    private sealed class PromptRecorder : Excise.App.Services.IUserDialogService
    {
        public string? Prompt { get; private set; }

        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;

        public Task<bool> ShowConfirmAsync(string title, string message) => Task.FromResult(true);

        public Task<Excise.App.Services.UnsavedChangesDecision> ShowUnsavedChangesAsync(
            string title, string message, string saveActionText)
        {
            Prompt = message;
            return Task.FromResult(Excise.App.Services.UnsavedChangesDecision.Cancel);
        }
    }

    private static async Task<TextBox> ClickAndTypeAsync(MainWindow window, PdfViewerControl viewer, string name, string text)
    {
        var box = await WaitForFieldOnPageAsync<TextBox>(window, viewer, name);
        var centre = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        window.KeyTextInput(text);
        return box;
    }

    /// <summary>
    /// #2284: a field still being typed in counts in the question asked before closing. The first
    /// row types only that; it used to close the window without asking, and lose the text.
    /// </summary>
    [FixedAvaloniaTheory(Timeout = 120000)]
    [InlineData(false, "has 1 form field edit not yet saved.")]
    [InlineData(true, "has 2 form field edits not yet saved.")]
    public async Task ClosingTheWindow_WhileTypingInAField_AsksAboutThatEditToo(bool anotherEdit, string expected)
    {
        var path = WriteFormPdf(pages: 2);
        try
        {
            var dialog = new PromptRecorder();
            var vm = MainWindowViewModelTestFactory.Create(dialogService: dialog);
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            await vm.LoadDocumentAsync(path);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;

            if (anotherEdit)
            {
                await ClickAndTypeAsync(window, viewer, "name1", "First");
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                vm.CurrentPageIndex = 1;
            }
            await ClickAndTypeAsync(window, viewer, anotherEdit ? "name2" : "name1", "5");
            vm.FileState.FormFieldEditsCount.Should().Be(anotherEdit ? 1 : 0, "fixture sanity: the last text is not committed");

            window.Close();
            for (var i = 0; i < 50 && dialog.Prompt == null; i++)
            {
                await Task.Delay(20);
                Dispatcher.UIThread.RunJobs();
            }

            dialog.Prompt.Should().Contain(expected);
            window.IsVisible.Should().BeTrue("Cancel keeps the window open");
            FieldValue(vm, anotherEdit ? "name2" : "name1").Should().Be("5");
            vm.FileState.MarkSaved();
            window.Close();
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    /// <summary>
    /// #2284: Save from the menu does not take the focus from the field, so the text in it was left
    /// out of the file. It must be in the copy, and the original must stay as it was.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task Save_WhileTypingInAField_WritesThatText_ToACopy()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var path = WriteFormPdf(pages: 1);
        var copy = Path.Combine(Path.GetTempPath(), $"excise-contform-typing-{Guid.NewGuid():N}.pdf");
        var original = File.ReadAllBytes(path);
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            vm.PickSavePdfPathOverride = () => Task.FromResult<string?>(copy);
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            await vm.LoadDocumentAsync(path);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            await ClickAndTypeAsync(window, viewer, "name1", "Echo5");

            await vm.SaveFileCommand.Execute();

            File.ReadAllBytes(path).Should().Equal(original, "Save a Copy leaves the original alone");
            MutoolTextExtractor.ExtractPage(copy, 1).Should().Contain("Echo5");
            window.Close();
        }
        finally
        {
            foreach (var f in new[] { path, copy })
                try { File.Delete(f); } catch { }
        }
    }

    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task OnlyRealizedPages_HoldFieldInputs()
    {
        const int pages = 40;
        var path = WriteFormPdf(pages);
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            await Task.Delay(200);
            await vm.LoadDocumentAsync(path);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;

            vm.CurrentPageIndex = pages - 1;
            await WaitForFieldOnPageAsync<TextBox>(window, viewer, $"name{pages}");

            ContinuousFieldInputs<TextBox>(viewer).Count.Should().BeLessThan(pages,
                "inputs belong to realized pages only, so a long form does not keep a text " +
                "box for every page it was ever scrolled past");
            ContinuousFieldInputs<TextBox>(viewer)
                .Select(t => (t.Tag as Excise.Core.Document.PdfField)?.FullName ?? string.Empty)
                .Should().NotContain(tip => tip.EndsWith("name1", StringComparison.Ordinal),
                    "page 1 scrolled out of the realized window and must have released its input");
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }
    /// <summary>
    /// Filling a field is the most common edit there is; Cmd+Z after a wrong one must
    /// work (#1660). Undo is judged by what gets SAVED, read back with mutool.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task FillingAField_CanBeUndoneAndRedone_AndTheSavedFileFollows()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var path = WriteFormPdf(pages: 1);
        var undone = Path.Combine(Path.GetTempPath(), $"excise-contform-undo-{Guid.NewGuid():N}.pdf");
        var redone = Path.Combine(Path.GetTempPath(), $"excise-contform-redo-{Guid.NewGuid():N}.pdf");
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            await Task.Delay(200);
            await vm.LoadDocumentAsync(path);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;

            var box = await WaitForFieldOnPageAsync<TextBox>(window, viewer, "name1");
            var centre = box!.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                window.MouseDown(centre, MouseButton.Left);
                window.MouseUp(centre, MouseButton.Left);
                window.KeyTextInput("Charlie3");
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            });
            await Task.Delay(100);

            vm.UndoMenuHeader.Should().Be("_Undo Edit field 'name1'");
            await vm.UndoCommand.Execute();
            FieldValue(vm, "name1").Should().BeNullOrEmpty("Undo puts back the value the field held before");
            await vm.SaveFileAsAsync(undone);
            MutoolTextExtractor.ExtractPage(undone, 1).Should().NotContain("Charlie3",
                "the undone value must not reach the saved file");

            // Save cleared the history, so redo is exercised on a fresh edit.
            var box2 = await WaitForFieldOnPageAsync<TextBox>(window, viewer, "name1");
            var centre2 = box2.TranslatePoint(new Point(box2.Bounds.Width / 2, box2.Bounds.Height / 2), window)!.Value;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                window.MouseDown(centre2, MouseButton.Left);
                window.MouseUp(centre2, MouseButton.Left);
                window.KeyTextInput("Delta4");
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            });
            await Task.Delay(100);
            await vm.UndoCommand.Execute();
            await vm.RedoCommand.Execute();
            FieldValue(vm, "name1").Should().Be("Delta4");
            await vm.SaveFileAsAsync(redone);
            MutoolTextExtractor.ExtractPage(redone, 1).Should().Contain("Delta4");
        }
        finally
        {
            foreach (var f in new[] { path, undone, redone })
                try { File.Delete(f); } catch { }
        }
    }

    /// <summary>
    /// The input on screen follows Undo and Redo (#2278), in both views, while it keeps the focus (Cmd+Z
    /// typed in the box). Undo changes only the field's value, so continuous view kept the page's inputs
    /// and the box went on showing the undone text; and a rebuild of the inputs took that text for typing
    /// not yet committed and put it back, so the next edit appended to it ("Charlie3Delta4").
    /// </summary>
    [FixedAvaloniaTheory(Timeout = 120000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UndoAndRedoOfAFill_ShowInTheInput_AndTheNextEditDoesNotAppendToTheUndoneText(bool continuous)
    {
        var path = WriteFormPdf(pages: 1);
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            await vm.LoadDocumentAsync(path);
            vm.ApplyContinuousScrollPreference(continuous);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;

            async Task<TextBox> Box()
            {
                TextBox? Find() => viewer.GetVisualDescendants().OfType<TextBox>()
                    .FirstOrDefault(t => t.Tag is PdfField f && f.FullName == "name1" && t.IsEffectivelyVisible && t.Bounds.Height > 0);
                for (var i = 0; i < 100 && Find() == null; i++)
                {
                    await Task.Delay(50);
                    window.UpdateLayout();
                }
                return Find() ?? throw new InvalidOperationException("fixture sanity: no input for name1 on screen");
            }

            async Task Settle()
            {
                for (var i = 0; i < 5; i++)
                {
                    await Task.Delay(50);
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }
            }

            void ClickAndType(TextBox box, string text)
            {
                var centre = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
                window.MouseDown(centre, MouseButton.Left);
                window.MouseUp(centre, MouseButton.Left);
                box.SelectAll();
                window.KeyTextInput(text);
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            }

            ClickAndType(await Box(), "Charlie3");
            FieldValue(vm, "name1").Should().Be("Charlie3", "fixture sanity: Enter stored the fill");

            await vm.UndoCommand.Execute();
            await Settle();
            FieldValue(vm, "name1").Should().BeNullOrEmpty();
            (await Box()).Text.Should().BeNullOrEmpty("the input shows the value Undo put back, not the undone text");

            await vm.RedoCommand.Execute();
            await Settle();
            (await Box()).Text.Should().Be("Charlie3", "the input shows the value Redo put back");

            await vm.UndoCommand.Execute();
            await Settle();
            await vm.ZoomInCommand.Execute(); // rebuilds every input, carrying over any uncommitted typing
            await Settle();
            (await Box()).Text.Should().BeNullOrEmpty("a rebuild must not take the undone text for typing not yet committed");

            var box = await Box();
            var at = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            window.KeyTextInput("Delta4");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            FieldValue(vm, "name1").Should().Be("Delta4", "the next edit starts from what the field holds");
            window.Close();
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    /// <summary>
    /// Tab moves to the next field of the same page, then on to the next page, with several pages'
    /// inputs in the tree (#2280). Each page numbered its inputs' tab order from 0, so pages shared tab
    /// indexes and Tab from page 2's first field went to the first field with the next index anywhere:
    /// page 1's second field, which focusing scrolled into view (the view jumped to page 1).
    /// </summary>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task Tab_GoesToTheNextFieldOnTheSamePage_ThenTheNextPage_WithOtherPagesRealized()
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-contform-tab-{Guid.NewGuid():N}.pdf");
        using (var doc = PdfDocument.CreateNew())
        {
            for (var p = 1; p <= 3; p++)
            {
                doc.Pages.AddBlank();
                doc.AddTextField(p, new PdfRectangle(72, 700, 300, 724), $"p{p}a");
                doc.AddTextField(p, new PdfRectangle(72, 600, 300, 624), $"p{p}b");
            }
            doc.Save(path);
        }
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            await vm.LoadDocumentAsync(path);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            vm.ViewMode.Should().Be(PdfViewMode.Continuous);
            for (var i = 0; i < 6; i++) await vm.ZoomOutCommand.Execute(); // all three pages realized at once

            TextBox Input(string name) => ContinuousFieldInputs<TextBox>(viewer)
                .Single(t => t.Tag is PdfField f && f.FullName == name);
            foreach (var name in new[] { "p1a", "p1b", "p2a", "p2b", "p3a" })
                await WaitForFieldInputAsync<TextBox>(window, viewer, name, t => t.Tag is PdfField f && f.FullName == name);

            string? TabFrom(string name)
            {
                Input(name).Focus();
                window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                return (TopLevel.GetTopLevel(window)!.FocusManager!.GetFocusedElement() as Control)?.Tag is PdfField f ? f.FullName : null;
            }

            TabFrom("p2a").Should().Be("p2b", "Tab from a page's first field goes to its second");
            TabFrom("p2b").Should().Be("p3a", "Tab from a page's last field goes on to the next page");
            TabFrom("p1b").Should().Be("p2a", "and page 1's last field to page 2");
            window.Close();
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    /// <summary>
    /// Tab from the last field of a page goes to the next page that has one, and Shift+Tab back, also when that
    /// page is out of view and has no inputs yet (#2634): Tab went to the toolbar.
    /// </summary>
    [FixedAvaloniaTheory(Timeout = 120000)]
    [InlineData(PdfViewMode.Continuous)]
    [InlineData(PdfViewMode.SinglePage)]
    public async Task Tab_GoesOnToAFieldOnAPageOutOfView_AndShiftTabBack(PdfViewMode mode)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-contform-far-{Guid.NewGuid():N}.pdf");
        using (var doc = PdfDocument.CreateNew())
        {
            for (var p = 1; p <= 6; p++) doc.Pages.AddBlank();
            doc.AddTextField(1, new PdfRectangle(72, 700, 300, 724), "first");
            doc.AddTextField(1, new PdfRectangle(72, 650, 300, 674), "last");
            doc.AddTextField(5, new PdfRectangle(72, 60, 300, 84), "far");
            doc.Save(path);
        }
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            await vm.LoadDocumentAsync(path);
            vm.ViewMode = mode;
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            string? Focused() => (TopLevel.GetTopLevel(window)!.FocusManager!.GetFocusedElement() as Control)?.Tag is PdfField f ? f.FullName : null;
            TextBox? Input(string name) => viewer.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(t => t.IsEffectivelyVisible && t.Bounds.Height > 0 && t.Tag is PdfField f && f.FullName == name);
            async Task Until(Func<bool> done)
            {
                for (var i = 0; i < 100 && !done(); i++) { window.UpdateLayout(); await Task.Delay(50); }
            }

            await Until(() => Input("last") != null);
            Input("last")!.Focus();
            window.KeyTextInput("typed");
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            await Until(() => Focused() == "far");
            Focused().Should().Be("far");
            FieldValue(vm, "last").Should().Be("typed");
            var at = Input("far")!.TranslatePoint(default, viewer)!.Value;
            at.Y.Should().BeInRange(0, viewer.Bounds.Height - 10, "the field is on screen");
            await Until(() => vm.CurrentPageIndex == 4);
            vm.CurrentPageIndex.Should().Be(4);

            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
            await Until(() => Focused() == "last");
            Focused().Should().Be("last");

            Input("last")!.Focus();
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            await Until(() => Focused() == "far");
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Focused().Should().BeNull("after the document's last field Tab leaves the page, as before");
            window.Close();
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static string? FieldValue(MainWindowViewModel vm, string name) =>
        vm.PdfCoreDocument!.GetAcroForm()!.FindField(name)!.Value;

    /// <summary>
    /// Three fields a name cannot tell apart (#1865): one with no /T anywhere (the empty full
    /// name, #1864) and two nameless kids of the field "Pair", which both take its name
    /// (§12.7.3.2). Each widget carries its own /TU, which is the key qpdf reports them by.
    /// </summary>
    private static string WriteFieldsANameCannotTellApartPdf()
    {
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 6 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> /Contents 4 0 R /Annots [5 0 R 9 0 R 10 0 R] >>",
            "<< /Length 0 >>\nstream\n\nendstream",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /TU (nameless) /V (Nobody) /Rect [72 700 300 720] /P 3 0 R >>",
            "<< /FT /Tx /T (Pair) /Kids [7 0 R 8 0 R] >>",
            "<< /Parent 6 0 R /V (One) /Kids [9 0 R] >>",
            "<< /Parent 6 0 R /V (Two) /Kids [10 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Parent 7 0 R /TU (first) /Rect [72 600 300 620] /P 3 0 R >>",
            "<< /Type /Annot /Subtype /Widget /Parent 8 0 R /TU (second) /Rect [72 500 300 520] /P 3 0 R >>",
        };
        var sb = new System.Text.StringBuilder("%PDF-1.7\n");
        var offsets = new long[objects.Length];
        for (var i = 0; i < objects.Length; i++)
        {
            offsets[i] = sb.Length;
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = sb.Length;
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            sb.Append($"{offset:D10} 00000 n \n");
        sb.Append($"trailer << /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");

        var path = Path.Combine(Path.GetTempPath(), $"excise-contform-names-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, System.Text.Encoding.Latin1.GetBytes(sb.ToString()));
        return path;
    }

    /// <summary>
    /// qpdf's own reading of the saved form: each widget's value keyed by its /TU, and
    /// /NeedAppearances. Not excise's parser, which would read its own write back.
    /// </summary>
    internal static (System.Collections.Generic.Dictionary<string, string?> ValueByTooltip, bool NeedAppearances)
        QpdfFormFields(string pdf)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("qpdf", $"--json=2 --json-key=acroform \"{pdf}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var process = System.Diagnostics.Process.Start(psi)!;
        // #1068/#1516: drain both pipes concurrently and bound the wait.
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("qpdf did not exit within 30s (#1516).");
        }
        _ = stderr.GetAwaiter().GetResult();

        using var json = System.Text.Json.JsonDocument.Parse(stdout.GetAwaiter().GetResult());
        var acroform = json.RootElement.GetProperty("acroform");
        var values = new System.Collections.Generic.Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var field in acroform.GetProperty("fields").EnumerateArray())
        {
            // qpdf writes a text string as "u:<text>".
            var value = field.GetProperty("value").GetString();
            values[field.GetProperty("alternativename").GetString()!] =
                value != null && value.StartsWith("u:", StringComparison.Ordinal) ? value[2..] : value;
        }
        return (values, acroform.GetProperty("needappearances").GetBoolean());
    }

    private static async Task FillAsync(MainWindow window, PdfViewerControl viewer, string shown, string typed)
    {
        var box = await WaitForFieldInputAsync<TextBox>(window, viewer, shown, t => t.Text == shown);
        var centre = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.MouseDown(centre, MouseButton.Left);
            window.MouseUp(centre, MouseButton.Left);
            box.SelectAll();
            window.KeyTextInput(typed);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        });
        await Task.Delay(100);
    }

    /// <summary>
    /// #1865: the edit reached the document by FULL NAME. The nameless field's edit found no
    /// field, and an edit to the second "Pair" kid was written into the first one as well.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task FieldsANameCannotTellApart_EachKeepTheirOwnValue_InTheSavedFile()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var path = WriteFieldsANameCannotTellApartPdf();
        var saved = Path.Combine(Path.GetTempPath(), $"excise-contform-names-out-{Guid.NewGuid():N}.pdf");
        var window = new MainWindow { Width = 1280, Height = 900 };
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            window.DataContext = vm;
            window.Show();
            await Task.Delay(200);
            await vm.LoadDocumentAsync(path);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;

            await FillAsync(window, viewer, "Nobody", "Zulu1");
            await FillAsync(window, viewer, "Two", "Yankee2");
            await vm.SaveFileAsAsync(saved);

            var (values, needAppearances) = QpdfFormFields(saved);
            values.Should().Equal(new System.Collections.Generic.Dictionary<string, string?>
            {
                ["nameless"] = "Zulu1",
                ["first"] = "One",
                ["second"] = "Yankee2",
            }, "each edit belongs to the field the user typed into, and no other");
            needAppearances.Should().BeTrue(
                "a field read from a file is not redrawn; the saved form asks the reader to redraw it");
        }
        finally
        {
            window.Close();
            try { File.Delete(path); } catch { }
            try { File.Delete(saved); } catch { }
        }
    }

    /// <summary>
    /// #1865: Undo put the old value back by FULL NAME, so undoing the nameless field did
    /// nothing and undoing the second "Pair" kid overwrote the first.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task FieldsANameCannotTellApart_UndoPutsBackEachOwnValue_InTheSavedFile()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var path = WriteFieldsANameCannotTellApartPdf();
        var saved = Path.Combine(Path.GetTempPath(), $"excise-contform-names-undo-{Guid.NewGuid():N}.pdf");
        var window = new MainWindow { Width = 1280, Height = 900 };
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            window.DataContext = vm;
            window.Show();
            await Task.Delay(200);
            await vm.LoadDocumentAsync(path);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;

            await FillAsync(window, viewer, "Nobody", "Zulu1");
            await FillAsync(window, viewer, "Two", "Yankee2");
            await vm.UndoCommand.Execute();
            await vm.UndoCommand.Execute();
            await vm.SaveFileAsAsync(saved);

            QpdfFormFields(saved).ValueByTooltip.Should().Equal(new System.Collections.Generic.Dictionary<string, string?>
            {
                ["nameless"] = "Nobody",
                ["first"] = "One",
                ["second"] = "Two",
            }, "undoing both edits must put back what each field held, and touch no other field");
        }
        finally
        {
            window.Close();
            try { File.Delete(path); } catch { }
            try { File.Delete(saved); } catch { }
        }
    }

    /// <summary>
    /// #1842 step 5: a press on a continuous-view field belongs to the field. The root
    /// pointer handlers listen with handledEventsToo, so they must recognise the event as
    /// the continuous view's own overlay's (<c>IsOwnOverlayEvent</c>) and leave it alone;
    /// otherwise, in text-selection mode, the click would also begin a page text
    /// selection, which throws away the selection the reader already has.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task ClickingIntoAField_KeepsTheTextSelection_TheReaderAlreadyHas()
    {
        var document = PdfDocument.Open(Excise.App.Tests.Utilities.TestPdfGenerator.CreateSimplePdf("Selectable text above a field"));
        document.AddTextField(1, new PdfRectangle(72, 500, 300, 524), "below");

        var viewer = new PdfViewerControl();
        var window = new Window { Content = viewer, Width = 1000, Height = 900 };
        window.Show();
        viewer.Document = document;
        viewer.PageFormFieldsProvider = page => document.GetPage(page).GetFormFields();
        viewer.ViewMode = PdfViewMode.Continuous;
        viewer.InteractionMode = InteractionMode.TextSelection;
        try
        {
            var items = viewer.ContinuousPart.ContinuousItems!;
            await Controls.ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
            TextBox? box = null;
            for (int i = 0; i < 150 && box == null; i++)
            {
                window.UpdateLayout();
                box = ContinuousFieldInputs<TextBox>(viewer).FirstOrDefault(t => t.Bounds.Height > 0);
                if (box == null) await Task.Delay(100);
            }
            box.Should().NotBeNull("fixture: the continuous view shows the field's input");

            viewer.SelectAllText(1).Should().BeTrue("fixture: page 1 has text to select");
            var slot = items.ItemsSource!.Cast<PdfPageSlot>().Single(s => s.PageNumber == 1);
            int highlighted = slot.SelectionRects.Count;
            highlighted.Should().BeGreaterThan(0, "fixture: the selection is drawn on the page");

            var centre = box!.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                window.MouseDown(centre, MouseButton.Left);
                window.MouseUp(centre, MouseButton.Left);
            });
            for (int i = 0; i < 4; i++) { await Task.Delay(25); window.UpdateLayout(); }

            box.IsFocused.Should().BeTrue("the click goes to the field");
            slot.SelectionRects.Count.Should().Be(highlighted,
                "a click into a field is not a text-selection gesture: the reader's selection stays");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            document.Dispose();
        }
    }
}
