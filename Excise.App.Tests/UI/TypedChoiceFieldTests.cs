using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>Drop-downs in a form: those that take a typed answer (#2639), and arrow keys an input has no use for (#2637).</summary>
[Collection("AvaloniaTests")]
public class TypedChoiceFieldTests
{
    private static string WritePdf(bool typed)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-choice-{Guid.NewGuid():N}.pdf");
        using var doc = PdfDocument.CreateNew();
        for (var p = 1; p <= 3; p++) doc.Pages.AddBlank();
        doc.AddChoiceField(1, new PdfRectangle(72, 600, 300, 624), "pick", new[] { "Red", "Green" });
        doc.AddTextField(1, new PdfRectangle(72, 500, 300, 524), "next");
        var field = doc.GetAcroForm()!.FindField("pick")!;
        if (typed)
            field.RawDictionary.SetInt("Ff", 0x60000);
        else
            field.RawDictionary.Remove("Opt");
        doc.Save(path);
        return path;
    }

    private static object? Focused(MainWindow window) => TopLevel.GetTopLevel(window)!.FocusManager!.GetFocusedElement();

    private static bool FocusIsIn(Control input, MainWindow window) => input.IsKeyboardFocusWithin && Focused(window) is Control;

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AnAnswerNotOnTheList_IsTyped_Stored_AndTabGoesOn()
    {
        var path = WritePdf(typed: true);
        var saved = path + ".out.pdf";
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            await vm.LoadDocumentAsync(path);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            var combo = await ContinuousFormFillTests.WaitForFieldOnPageAsync<ComboBox>(window, viewer, "pick");

            var at = combo.TranslatePoint(new Point(20, combo.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Focused(window).Should().BeOfType<TextBox>("a click in the box starts typing");
            window.KeyTextInput("Teal 7");
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            vm.PdfCoreDocument!.GetAcroForm()!.FindField("pick")!.Value.Should().Be("Teal 7");
            (Focused(window) as Control)?.Tag.Should().BeOfType<PdfField>().Which.FullName.Should().Be("next", "one Tab leaves the drop-down");

            combo.Focus();
            Dispatcher.UIThread.RunJobs();
            Focused(window).Should().BeOfType<TextBox>("Shift+Tab or a rebuild puts the caret in the box too");
            window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
            (Focused(window) as TextBox)!.SelectAll();
            window.KeyTextInput("Green");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            vm.PdfCoreDocument!.GetAcroForm()!.FindField("pick")!.Value.Should().Be("Green");

            (Focused(window) as TextBox)!.SelectAll();
            window.KeyTextInput("Reference 12");
            await vm.SaveFileAsAsync(saved);
            using var reopened = PdfDocument.Open(saved);
            reopened.GetAcroForm()!.FindField("pick")!.Value.Should().Be("Reference 12", "Save keeps what is typed and not yet left");
            window.Close();
        }
        finally
        {
            File.Delete(path);
            File.Delete(saved);
        }
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ArrowKeysInAnEmptyDropDown_LeaveThePageAndTheFocus()
    {
        var path = WritePdf(typed: false);
        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            await vm.LoadDocumentAsync(path);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            var combo = await ContinuousFormFillTests.WaitForFieldOnPageAsync<ComboBox>(window, viewer, "pick");
            combo.ItemCount.Should().Be(0, "fixture sanity");
            combo.Focus();

            foreach (var key in new[] { PhysicalKey.ArrowDown, PhysicalKey.ArrowUp, PhysicalKey.ArrowRight, PhysicalKey.ArrowDown })
            {
                window.KeyPressQwerty(key, RawInputModifiers.None);
                window.KeyReleaseQwerty(key, RawInputModifiers.None);
                await Task.Delay(50);
                FocusIsIn(combo, window).Should().BeTrue($"{key} is not a way out of the field");
                vm.CurrentPageIndex.Should().Be(0);
            }
            window.Close();
        }
        finally
        {
            File.Delete(path);
        }
    }
}
