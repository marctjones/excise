using System;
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
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// The W-9's line 3a tax-classification boxes, clicked as a user clicks them (#2285): the seven boxes
/// are one XFA value, so checking a second unchecks the first, its input shows that, and Undo and Redo
/// move both.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class SharedCheckBoxTests
{
    private const string Box = "topmostSubform[0].Page1[0].Boxes3a-b_ReadOrder[0].c1_1[";
    private const string Individual = Box + "0]";
    private const string SCorporation = Box + "2]";

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task W9_CheckingASecondTaxClassification_UnchecksTheFirst_AndUndoRedoMoveBoth(bool continuous)
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "federal", "irs-w9.pdf");
        OracleTools.Require(path != null && System.IO.File.Exists(path), "corpus file test-pdfs/federal/irs-w9.pdf");
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(path!);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        vm.ApplyContinuousScrollPreference(continuous);
        vm.ZoomLevel = 2.0;
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        try
        {
            var form = vm.PdfCoreDocument!.GetAcroForm()!;
            string? Value(string name) => form.FindField(name)!.Value;

            await Click(window, viewer, Individual);
            Value(Individual).Should().Be("1", "fixture sanity: the click checked Individual");
            await Click(window, viewer, SCorporation);
            await vm.FormFields.LinkedRefresh;

            Value(SCorporation).Should().Be("3");
            Value(Individual).Should().Be("Off",
                "the boxes are one XFA value (bind match=\"global\"): checking S corporation unchecks Individual");
            await InputShouldBe(window, viewer, Individual, isChecked: false, "the rebuilt input shows Individual unchecked");

            await vm.UndoCommand.Execute();
            Value(SCorporation).Should().Be("Off", "Undo takes back the S corporation check");
            Value(Individual).Should().Be("1", "and puts back the Individual check it removed");
            await InputShouldBe(window, viewer, Individual, isChecked: true, "the input shows the restored check");

            await vm.RedoCommand.Execute();
            Value(SCorporation).Should().Be("3", "Redo checks S corporation again");
            Value(Individual).Should().Be("Off", "and unchecks Individual again");
            await InputShouldBe(window, viewer, Individual, isChecked: false, "the input follows the Redo");
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task<CheckBox> Input(Window window, PdfViewerControl viewer, string name)
    {
        CheckBox? Find() => viewer.GetVisualDescendants().OfType<CheckBox>()
            .FirstOrDefault(c => c.Tag is PdfField f && f.FullName == name && c.IsEffectivelyVisible && c.Bounds.Width > 0);
        for (int i = 0; i < 100 && Find() == null; i++)
        {
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
        return Find() ?? throw new InvalidOperationException($"fixture sanity: no input for {name} on screen");
    }

    /// <summary>Polled: the inputs are built again after the change, on the dispatcher.</summary>
    private static async Task InputShouldBe(Window window, PdfViewerControl viewer, string name, bool isChecked, string because)
    {
        var input = await Input(window, viewer, name);
        for (int i = 0; i < 60 && input.IsChecked != isChecked; i++)
        {
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            input = await Input(window, viewer, name);
        }
        input.IsChecked.Should().Be(isChecked, because);
    }

    private static async Task Click(Window window, PdfViewerControl viewer, string name)
    {
        var box = await Input(window, viewer, name);
        var centre = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
        window.MouseMove(centre);
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}
