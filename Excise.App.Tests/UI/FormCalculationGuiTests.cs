using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.App.Controls;
using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Excise.Forms;
using Excise.TestSupport;
using Excise.Rendering.Verification;
using Xunit;
using F = Excise.TestSupport.FormScriptFixtures;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2369: typing into a form's boxes updates its totals on screen, Undo and Redo carry them along, what is
/// saved shows the formatted text, and a form whose scripts excise does not run says so.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class FormCalculationGuiTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("excise-calc-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
    }

    private async Task<(MainWindow Window, MainWindowViewModel Vm)> Open(byte[] pdf, string name = "form.pdf")
    {
        var path = Path.Combine(_directory, name);
        await File.WriteAllBytesAsync(path, pdf);
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await vm.LoadDocumentAsync(path);
        await Settle(window);
        return (window, vm);
    }

    private static async Task Settle(Window window)
    {
        for (var i = 0; i < 6; i++)
        {
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static TextBox Box(Window window, string field) =>
        window.GetVisualDescendants().OfType<TextBox>().First(b => b.Tag is PdfField f && f.FullName == field && b.IsEffectivelyVisible);

    private static void Type(Window window, string field, string text)
    {
        var box = Box(window, field);
        box.Focus().Should().BeTrue();
        box.Text = text;
        Box(window, "Note").Focus().Should().BeTrue();
        Dispatcher.UIThread.RunJobs();
    }

    [FixedAvaloniaFact]
    public async Task TypingUpdatesTheTotals_UndoAndRedoCarryThem_AndTheSavedPageShowsThem()
    {
        OracleTools.Require(Mutool.IsAvailable, "mutool");
        var (window, vm) = await Open(F.Build(F.ExpenseReport));
        try
        {
            vm.FormScriptsNotice.IsOpen.Should().BeFalse("every script of this form is a standard call");
            Type(window, "Qty1", "3");
            Type(window, "Price1", "$1,234.50");
            Type(window, "Rate", "8%");
            Box(window, "Price1").Text.Should().Be("$1,234.50");
            Box(window, "Amount1").Text.Should().Be("$3,703.50");
            Box(window, "Total").Text.Should().Be("$3,999.78");

            var price = Box(window, "Price1");
            price.Focus();
            price.Text.Should().Be("1234.50", "the box is edited as the plain value");
            Box(window, "Note").Focus();

            Type(window, "Price1", "abc");
            Box(window, "Price1").Text.Should().Be("$1,234.50", "refused text does not stay as if stored");

            Type(window, "Qty1", "2");
            Box(window, "Total").Text.Should().Be("$2,666.52");
            await vm.History.UndoCommand.Execute();
            await Settle(window);
            Box(window, "Qty1").Text.Should().Be("3");
            Box(window, "Total").Text.Should().Be("$3,999.78");
            await vm.History.RedoCommand.Execute();
            await Settle(window);
            Box(window, "Total").Text.Should().Be("$2,666.52");

            var saved = Path.Combine(_directory, "saved.pdf");
            await vm.SaveFileAsAsync(saved);
            var text = MutoolTextExtractor.ExtractPage(saved, 1);
            text.Should().Contain("$2,666.52").And.Contain("$1,234.50").And.Contain("8.00%");
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public async Task ATotalAlreadyOnThePageIsReplaced_NotDrawnOver()
    {
        using var document = PdfDocument.Open(F.Build(F.ExpenseReport));
        foreach (var (name, value) in new[] { ("Qty1", "3"), ("Price1", "1234.5"), ("Rate", "8%") })
            document.GetAcroForm()!.FindField(name)!.Fill(value);
        var (window, _) = await Open(document.SaveToBytes());
        try
        {
            Type(window, "Qty1", "8");
            await Settle(window);
            Box(window, "Total").Text.Should().Be("$10,666.08");
            XfaFieldClickFocusTests.ValuesShouldShowOnce(window, window.GetVisualDescendants().OfType<PdfViewerControl>().First(), "a new total");
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public async Task ANegativeAmountShowsRedWhenItsFormatSaysSo()
    {
        const string red = "(2, 0, 3, 0, \"$\", true);";
        var (window, _) = await Open(F.Build(new F.Field("Balance", "AFNumber_Format" + red, "AFNumber_Keystroke" + red), new F.Field("Note")));
        try
        {
            Type(window, "Balance", "-5");
            await Settle(window);
            Box(window, "Balance").Text.Should().Be("($5.00)");
            RedIn(window, Box(window, "Balance")).Should().BeGreaterThan(10);
            Type(window, "Balance", "5");
            await Settle(window);
            RedIn(window, Box(window, "Balance")).Should().Be(0);
        }
        finally
        {
            window.Close();
        }
    }

    private static int RedIn(Window window, Control box)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame()!;
        using var bitmap = AnnotationPlacementAccuracyTests.Decode(frame);
        var origin = box.TranslatePoint(default, window)!.Value;
        var red = 0;
        for (var y = (int)origin.Y; y < origin.Y + box.Bounds.Height; y++)
            for (var x = (int)origin.X; x < origin.X + box.Bounds.Width; x++)
            {
                var c = bitmap.GetPixel(x, y);
                if (c.Red > 200 && c.Green < 80 && c.Blue < 80) red++;
            }
        return red;
    }

    [FixedAvaloniaFact]
    public async Task ATotalOnlyAScriptWouldCalculate_IsNamedInTheBanner()
    {
        var (window, vm) = await Open(F.Build(
            new F.Field("A"),
            new F.Field("Total", Calculate: "event.value = this.getField('A').value * 2;")));
        try
        {
            vm.FormScriptsNotice.IsOpen.Should().BeTrue();
            vm.FormScriptsNotice.Severity.Should().Be(NoticeSeverity.Warning);
            vm.FormScriptsNotice.Message.Should().Contain("Total");
            var banner = window.GetVisualDescendants().OfType<Excise.App.Controls.NoticeBar>().Single(b => b.Name == "FormScriptsInfoBar");
            banner.IsOpen.Should().BeTrue("the banner is bound");
            await vm.LoadDocumentAsync(await Write(F.Build(F.Timesheet)));
            vm.FormScriptsNotice.IsOpen.Should().BeFalse("the banner described the previous document");
        }
        finally
        {
            window.Close();
        }
    }

    private async Task<string> Write(byte[] pdf)
    {
        var path = Path.Combine(_directory, "next.pdf");
        await File.WriteAllBytesAsync(path, pdf);
        return path;
    }
}
