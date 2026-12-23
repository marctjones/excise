using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2275: in the window, a mouse click in a form field's box focuses its input, typed text commits
/// through the field's write-back, and a field of a dynamic XFA form gets an input the size of the box
/// the form draws, not of the whole field with its caption (the generated widget's <c>/Rect</c>; on the
/// Ohio report that was the whole 468 pt row, label included). The AcroForm IRS W-9 is the control.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class XfaFieldClickFocusTests
{
    private const string ImmFamilyName = "form1[0].Page1[0].PersonalDetails[0].Name[0].FamilyName[0]";
    private const string ImmCity = "form1[0].Page1[0].PersonalDetails[0].PlaceBirthCity[0]";
    private const string OhioRegisteredVoters = "ElectCollect[0].Statistics[0].Number_of_Registered_Voters[0]";
    private const string OhioFilingFeesSubtotal = "ElectCollect[0].Election_Statistical_Information[0].Filing_Fees[0].Filing_Fees_Subtotal[0]";
    private const string W9Line1 = "topmostSubform[0].Page1[0].f1_01[0]";

    private static string Corpus(string folder, string name)
    {
        var path = TestRepoLayout.FindFile("test-pdfs", folder, name);
        OracleTools.Require(path != null && System.IO.File.Exists(path), $"corpus file test-pdfs/{folder}/{name}");
        return path!;
    }

    private static async Task<(MainWindowViewModel Vm, MainWindow Window, PdfViewerControl Viewer)> Show(
        string folder, string name, bool continuous)
    {
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(Corpus(folder, name));
        // Tall enough that Ohio's row is inside the viewer: at 900 its centre is on the edge of the status bar.
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 1000 };
        window.Show();
        vm.ApplyContinuousScrollPreference(continuous);
        return (vm, window, window.FindControl<PdfViewerControl>("PdfViewerControl")!);
    }

    private static async Task<TextBox> WaitForBox(Window window, PdfViewerControl viewer, string fullName)
    {
        TextBox? Find() => viewer.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(c => c.Tag is PdfField f && f.FullName == fullName && c.IsEffectivelyVisible && c.Bounds.Width > 0);
        for (int i = 0; i < 100 && Find() == null; i++)
        {
            await Task.Delay(50);
            window.UpdateLayout();
        }
        return Find() ?? throw new InvalidOperationException($"fixture sanity: no input for {fullName} on screen");
    }

    /// <summary>Move to the box's centre, press and release, as a mouse does.</summary>
    private static void Click(Window window, TextBox box)
    {
        // Headless draws a tooltip inside the window, over the pointer, where it takes the click. On a desktop
        // a tooltip is a window of its own, beside the pointer.
        ToolTip.SetServiceEnabled(box, false);
        ToolTip.SetIsOpen(box, false);
        window.UpdateLayout();
        var centre = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
        window.MouseMove(centre - new Point(4, 4));
        window.MouseMove(centre);
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        window.UpdateLayout();
    }

    private static void ClickTypeAndTab(Window window, TextBox box, string text)
    {
        Click(window, box);
        box.IsKeyboardFocusWithin.Should().BeTrue("a click in the field's box gives its input the keyboard focus");
        window.KeyTextInput(text);
        box.Text.Should().Be(text, "the keys went into the focused input");
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
    }

    /// <summary>
    /// The input on screen covers exactly the rectangle the factory says (zoom aside): the same scale
    /// across and down, so neither view sizes it from the whole field.
    /// </summary>
    private static void ShouldBeSizedFrom(TextBox box, PdfRectangle inputRect)
    {
        var scaleX = box.Bounds.Width / inputRect.Width;
        var scaleY = box.Bounds.Height / inputRect.Height;
        scaleY.Should().BeApproximately(scaleX, 0.05 * scaleX, "the input is sized from the field's input rectangle on both axes");
    }

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Imm_ClickInTheDrawnBox_FocusesTheInput_AndTheTypedTextIsStored(bool continuous)
    {
        var (vm, window, viewer) = await Show("xfa-real", "imm5257e.pdf", continuous);
        try
        {
            foreach (var (name, text) in new[] { (ImmFamilyName, "Hopper"), (ImmCity, "Arlington") })
            {
                var box = await WaitForBox(window, viewer, name);
                var field = (PdfField)box.Tag!;
                var input = FormFieldInputFactory.InputRect(field)!.Value;
                var whole = field.Rect!.Value;

                // IMM puts the caption above the box: the input is the box under it, full width.
                input.Height.Should().BeLessThan(whole.Height * 0.8, $"{name}: the caption is not part of the input");
                input.Bottom.Should().BeGreaterThanOrEqualTo(whole.Bottom);
                input.Top.Should().BeLessThan(whole.Top);
                ShouldBeSizedFrom(box, input);

                ClickTypeAndTab(window, box, text);
                await vm.FormFields.XfaRefresh;
                vm.PdfCoreDocument!.GetAcroForm()!.FindField(name)!.Value.Should().Be(text,
                    $"{name}: Tab out of the clicked box committed the typed text through the XFA write-back");
            }
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// The issue's own steps on Ohio: the "Registered voters" row, where the label fills the row and the
    /// box is at its right end. Its input is that box; a click in it focuses the input, and 12345 typed
    /// and Tabbed out of is stored through the XFA write-back.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task Ohio_RegisteredVoters_TheInputIsTheDrawnBox_AndTakesAClickAndTheTypedValue()
    {
        var (vm, window, viewer) = await Show("xfa-real", "ohio-expense-report.pdf", continuous: true);
        try
        {
            var row = await WaitForBox(window, viewer, OhioRegisteredVoters);
            var field = (PdfField)row.Tag!;
            var input = FormFieldInputFactory.InputRect(field)!.Value;
            var whole = field.Rect!.Value;
            input.Width.Should().BeLessThan(whole.Width * 0.25, "the input is the box, not the row with its label");
            input.Right.Should().BeApproximately(whole.Right, 4, "the box is at the row's right end, inside the field's margin");
            ShouldBeSizedFrom(row, input);
            row.IsEnabled.Should().BeTrue("the field's bind picture is supported since #2019");

            ClickTypeAndTab(window, row, "12345");
            await vm.FormFields.XfaRefresh;
            vm.PdfCoreDocument!.GetAcroForm()!.FindField(OhioRegisteredVoters)!.Value.Should().Be("12345");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The AcroForm control: line 1 of the W-9 takes the click and the typed text, in either view.</summary>
    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task W9_ClickInLine1_FocusesTheInput_AndTheTypedTextIsStored(bool continuous)
    {
        var (vm, window, viewer) = await Show("federal", "irs-w9.pdf", continuous);
        try
        {
            var box = await WaitForBox(window, viewer, W9Line1);
            var field = (PdfField)box.Tag!;
            FormFieldInputFactory.InputRect(field).Should().Be(field.Rect, "an AcroForm field's input is its widget rectangle");

            ClickTypeAndTab(window, box, "Test Name");
            vm.PdfCoreDocument!.GetAcroForm()!.FindField(W9Line1)!.Value.Should().Be("Test Name");
            vm.FileState.HasUnsavedChanges.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// A field of a dynamic XFA form shows its value once (#2280). Its page draws the value in the form's
    /// picture and alignment ("$0.00", right-aligned); the input drew it again at the left, so Ohio's GRAND
    /// TOTAL read "$0.00   $0.00", and "7   7" after 7 was typed. Measured as dark ink inside each box:
    /// with the inputs shown it must be what the page alone draws, before an edit and after one.
    /// </summary>
    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ohio_AFieldNotBeingEdited_ShowsItsValueOnce_TheInputDrawsItOnlyWhileEditing(bool continuous)
    {
        var (vm, window, viewer) = await Show("xfa-real", "ohio-expense-report.pdf", continuous);
        try
        {
            // With no edits only the totals show a value; the first are on page 2 ("$0.00", read-only).
            await vm.NextPageCommand.Execute();
            await WaitForBox(window, viewer, OhioFilingFeesSubtotal);
            await Task.Delay(300);
            ValuesShouldShowOnce(window, viewer, "before an edit");

            await vm.PreviousPageCommand.Execute();
            var row = await WaitForBox(window, viewer, OhioRegisteredVoters);
            await Task.Delay(300);
            ClickTypeAndTab(window, row, "7");
            await vm.FormFields.XfaRefresh;
            await WaitForBox(window, viewer, OhioRegisteredVoters);
            await Task.Delay(300);
            window.UpdateLayout();
            ValuesShouldShowOnce(window, viewer, "after 7 and Tab");

            var edited = await WaitForBox(window, viewer, OhioRegisteredVoters);
            Click(window, edited);
            edited.IsKeyboardFocusWithin.Should().BeTrue("fixture sanity: the click focused the box");
            edited.Text.Should().Be("7", "fixture sanity: the box holds the stored value while edited");
            var withText = InkIn(window, edited);
            edited.Text = string.Empty;
            var caretAndBorder = InkIn(window, edited);
            edited.Text = "7";
            withText.Should().BeGreaterThan(caretAndBorder + 10,
                "while it is being edited the box draws the value typed into it, not only its caret and border");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Every box on screen whose field shows a value adds no ink to what its page draws there.</summary>
    internal static void ValuesShouldShowOnce(Window window, PdfViewerControl viewer, string when)
    {
        var boxes = viewer.GetVisualDescendants().OfType<Control>()
            .Where(b => b is TextBox or ComboBox && b.Tag is PdfField f && !string.IsNullOrEmpty(f.XfaDisplayText ?? f.Value)
                        && b.IsEffectivelyVisible && b.Bounds.Width > 0 && !b.IsKeyboardFocusWithin)
            .Where(b => b.TranslatePoint(default, window) is { } p && p.Y >= 0 && p.Y + b.Bounds.Height <= window.Bounds.Height)
            .ToList();
        boxes.Should().NotBeEmpty($"fixture sanity ({when}): fields with values are on screen");

        var withInputs = boxes.Select(b => InkIn(window, b)).ToList();
        foreach (var b in boxes) b.Opacity = 0;
        var pageAlone = boxes.Select(b => InkIn(window, b)).ToList();
        foreach (var b in boxes) b.Opacity = 1;

        pageAlone.Sum().Should().BeGreaterThan(0, $"fixture sanity ({when}): the page draws the values");
        for (var i = 0; i < boxes.Count; i++)
        {
            var name = ((PdfField)boxes[i].Tag!).FullName;
            withInputs[i].Should().BeLessThanOrEqualTo(pageAlone[i] + 2,
                $"{when}: '{name}' shows '{((PdfField)boxes[i].Tag!).DisplayText}' once, as its page draws it, not again in its input");
        }
    }

    /// <summary>Dark pixels inside the box's border.</summary>
    internal static int InkIn(Window window, Control box)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame()!;
        using var bitmap = AnnotationPlacementAccuracyTests.Decode(frame);
        var origin = box.TranslatePoint(default, window)!.Value;
        var scale = bitmap.Width / window.Bounds.Width;
        // A combo box draws its arrow at the right, whoever draws the value.
        var right = origin.X + box.Bounds.Width - (box is ComboBox ? 36 : 2);
        int x0 = (int)((origin.X + 2) * scale), y0 = (int)((origin.Y + 2) * scale);
        int x1 = Math.Min(bitmap.Width, (int)(right * scale));
        int y1 = Math.Min(bitmap.Height, (int)((origin.Y + box.Bounds.Height - 2) * scale));
        var ink = 0;
        for (var y = Math.Max(0, y0); y < y1; y++)
            for (var x = Math.Max(0, x0); x < x1; x++)
            {
                var c = bitmap.GetPixel(x, y);
                if ((0.2126 * c.Red + 0.7152 * c.Green + 0.0722 * c.Blue) / 255.0 < 0.5) ink++;
            }
        return ink;
    }

    /// <summary>
    /// #2635: Tab scrolls to a field lower down, and the entry it commits lays the form out again. That put the
    /// view back where it was before the Tab, with the focus on a field off the screen.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task TabToAFieldBelowTheWindow_LeavesItInView_AfterTheFormIsLaidOutAgain()
    {
        static string Field(string name, string y) =>
            $"<field name=\"{name}\" x=\"1in\" y=\"{y}\" w=\"4in\" h=\"0.3in\"><ui><textEdit/></ui></field>";
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"excise-xfa-tab-{Guid.NewGuid():N}.pdf");
        System.IO.File.WriteAllBytes(path, XfaTestForms.BuildPdf(
            XfaTestForms.Template(Field("Top", "0.5in") + Field("Low", "9.5in"), layout: "position"), XfaTestForms.Data("")));
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(path);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 700 };
        window.Show();
        try
        {
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            vm.IsXfaNoticeOpen = false;
            ClickTypeAndTab(window, await WaitForBox(window, viewer, "form1[0].Top[0]"), "Hopper");
            await vm.FormFields.XfaRefresh;
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(50);
                window.UpdateLayout();
            }

            vm.PdfCoreDocument!.GetAcroForm()!.FindField("form1[0].Top[0]")!.Value.Should().Be("Hopper");
            var low = await WaitForBox(window, viewer, "form1[0].Low[0]");
            low.IsKeyboardFocusWithin.Should().BeTrue();
            var scroller = low.GetVisualAncestors().OfType<ScrollViewer>().First(s => s.Extent.Height > s.Viewport.Height);
            low.TranslatePoint(default, scroller)!.Value.Y.Should().BeInRange(0, scroller.Viewport.Height - low.Bounds.Height);
        }
        finally
        {
            window.Close();
            System.IO.File.Delete(path);
        }
    }
}
