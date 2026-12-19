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
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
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

    /// <summary>Move to the box's centre, press and release, as a mouse does; then type and press Tab.</summary>
    private static void ClickTypeAndTab(Window window, TextBox box, string text)
    {
        var centre = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
        window.MouseMove(centre - new Point(4, 4));
        window.MouseMove(centre);
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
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
}
