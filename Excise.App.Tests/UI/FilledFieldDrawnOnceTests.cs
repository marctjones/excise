using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Xunit;
using F = Excise.TestSupport.FormScriptFixtures;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2537: a filled field's text shows once. The page draws it, from the field's own appearance; the input over
/// it draws the text only while it is edited, and where the page draws none.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class FilledFieldDrawnOnceTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("excise-once-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
    }

    private static byte[] FilledForm(Action<PdfDocument>? change = null)
    {
        using var document = PdfDocument.Open(F.Build(new F.Field("Name"), new F.Field("City"), new F.Field("Note")));
        document.AddChoiceField(1, new PdfRectangle(100, 500, 300, 524), "Colour", ["Red", "Green"]);
        var form = document.GetAcroForm()!;
        form.FindField("Name")!.Fill("Hamilton");
        form.FindField("City")!.Fill("Washington");
        form.FindField("Colour")!.Fill("Green");
        change?.Invoke(document);
        return document.SaveToBytes();
    }

    private async Task<(MainWindow Window, MainWindowViewModel Vm, PdfViewerControl Viewer)> Open(byte[] pdf, bool continuous)
    {
        var path = Path.Combine(_directory, "form.pdf");
        await File.WriteAllBytesAsync(path, pdf);
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await vm.LoadDocumentAsync(path);
        vm.PageLayout.ApplyContinuousScrollPreference(continuous);
        await Settle(window);
        return (window, vm, window.GetVisualDescendants().OfType<PdfViewerControl>().First());
    }

    private static async Task Settle(Window window)
    {
        for (var i = 0; i < 8; i++)
        {
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static Control Input(PdfViewerControl viewer, string field) =>
        viewer.GetVisualDescendants().OfType<Control>().First(b => b.Tag is PdfField f && f.FullName == field && b.IsEffectivelyVisible);

    private static int PageInkUnder(Window window, Control input)
    {
        input.Opacity = 0;
        var ink = XfaFieldClickFocusTests.InkIn(window, input);
        input.Opacity = 1;
        return ink;
    }

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReopenedForm_ShowsEachValueOnce_ThroughAnEditUndoAndRedo(bool continuous)
    {
        var (window, vm, viewer) = await Open(FilledForm(), continuous);
        try
        {
            XfaFieldClickFocusTests.ValuesShouldShowOnce(window, viewer, "reopened");

            var name = (TextBox)Input(viewer, "Name");
            var oldInk = PageInkUnder(window, name);
            name.Focus().Should().BeTrue();
            name.Text = "MM";
            Input(viewer, "Note").Focus().Should().BeTrue();
            await Settle(window);
            Input(viewer, "Name").Should().BeSameAs(name, "a fill keeps the inputs, so the next one keeps the focus");
            Input(viewer, "Note").IsKeyboardFocusWithin.Should().BeTrue();
            var newInk = PageInkUnder(window, name);
            newInk.Should().BeInRange(1, oldInk - 1, "the page draws the new value in place of the old one");
            XfaFieldClickFocusTests.ValuesShouldShowOnce(window, viewer, "after an edit");

            var colour = (ComboBox)Input(viewer, "Colour");
            colour.SelectedItem = "Red";
            await Settle(window);
            XfaFieldClickFocusTests.ValuesShouldShowOnce(window, viewer, "after a choice");
            await vm.History.UndoCommand.Execute();
            await Settle(window);

            await vm.History.UndoCommand.Execute();
            await Settle(window);
            PageInkUnder(window, Input(viewer, "Name")).Should().Be(oldInk);
            XfaFieldClickFocusTests.ValuesShouldShowOnce(window, viewer, "after Undo");
            await vm.History.RedoCommand.Execute();
            await Settle(window);
            PageInkUnder(window, Input(viewer, "Name")).Should().Be(newInk);
            XfaFieldClickFocusTests.ValuesShouldShowOnce(window, viewer, "after Redo");
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhereThePageDrawsNoText_TheInputDoes(bool continuous)
    {
        // Name: an appearance with no text in it, as a tool that only sets /V and NeedAppearances leaves it.
        var (window, vm, viewer) = await Open(FilledForm(document =>
        {
            var field = document.GetAcroForm()!.FindField("Name")!;
            field.Fill("");
            field.RawDictionary.Set("V", new PdfString("Hamilton"));
        }), continuous);
        try
        {
            var name = Input(viewer, "Name");
            PageInkUnder(window, name).Should().Be(0, "fixture sanity: the page draws no text there");
            XfaFieldClickFocusTests.InkIn(window, name).Should().BeGreaterThan(50, "a value must never be invisible");

            vm.PageDisplay.AreFieldAndLinkAnnotationsVisible = false;
            await Settle(window);
            var city = Input(viewer, "City");
            PageInkUnder(window, city).Should().Be(0, "fixture sanity: the viewer hides field widgets");
            XfaFieldClickFocusTests.InkIn(window, city).Should().BeGreaterThan(50);
            XfaFieldClickFocusTests.InkIn(window, Input(viewer, "Colour")).Should().BeGreaterThan(PageInkUnder(window, Input(viewer, "Colour")) + 20);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>#2539: Hidden (2) and NoView (32), ISO 32000-2 §12.5.3. A form keeps helper values in such fields.</summary>
    [FixedAvaloniaTheory]
    [InlineData(2)]
    [InlineData(32)]
    public async Task AFieldTheFormHides_GetsNoInput(int flag)
    {
        var (window, _, viewer) = await Open(FilledForm(document =>
            document.GetAcroForm()!.FindField("City")!.RawDictionary.SetInt("F", 4 | flag)), continuous: true);
        try
        {
            viewer.GetVisualDescendants().OfType<TextBox>().Select(b => (b.Tag as PdfField)?.FullName).OfType<string>()
                .Should().Contain("Name").And.NotContain("City");
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public async Task UntilThePageIsDrawnAgain_TheInputCoversTheOldValue()
    {
        var (window, _, viewer) = await Open(FilledForm(), continuous: true);
        try
        {
            var name = (TextBox)Input(viewer, "Name");
            var oldInk = PageInkUnder(window, name);
            viewer.ContinuousPart.DeferTileRenders = true; // the new drawing cannot land yet
            name.Focus();
            name.Text = "MM";
            Input(viewer, "Note").Focus();
            await Settle(window);
            PageInkUnder(window, name).Should().Be(oldInk, "fixture sanity: the old page is still on screen");
            XfaFieldClickFocusTests.InkIn(window, name).Should().BeInRange(1, oldInk - 1, "only the new, shorter value shows");
        }
        finally
        {
            window.Close();
        }
    }
}
