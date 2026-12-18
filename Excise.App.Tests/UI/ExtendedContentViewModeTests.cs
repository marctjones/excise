using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia.LogicalTree;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Rendering;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2088: the default view follows ISO 32000-2 §14.6, View ▸ Show Extended Layer Content also
/// paints what MuPDF and Ghostscript paint, and redaction mode ALWAYS paints the extended view,
/// whatever the toggle says. The fixture's form opens with a stray <c>EMC</c>, so HIDDENSECRET
/// is hidden under §14.6 and painted by MuPDF. A reviewer marking redactions must see it.
/// Checked through the real window: the viewer's own single-page render options, as bound
/// from the view model, rendered and measured.
/// </summary>
public sealed class ExtendedContentViewModeTests : IDisposable
{
    private const int Dpi = 72;
    private readonly ShownWindowTracker _windows = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"excise-2088-{Guid.NewGuid():N}.pdf");

    public void Dispose()
    {
        _windows.Dispose();
        File.Delete(_path);
    }

    private async Task<(MainWindow Window, MainWindowViewModel Vm, PdfViewerControl Viewer)> OpenAsync()
    {
        File.WriteAllBytes(_path, UnbalancedFormMarkedContentFixtures.StrayEmc());
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1280, Height = 900 });
        await vm.LoadDocumentAsync(_path);
        window.UpdateLayout();
        var viewer = window.GetLogicalDescendants().OfType<PdfViewerControl>().Single();
        return (window, vm, viewer);
    }

    /// <summary>Ink in the HIDDENSECRET row, rendered with the options the viewer would use.</summary>
    private int HiddenSecretInk(PdfViewerControl viewer)
    {
        var row = UnbalancedFormMarkedContentFixtures.StrayEmcRows.Single(r => r.Text == "HIDDENSECRET");
        var options = viewer.SinglePagePart.SinglePageRenderOptionsForTests(Dpi) with { AntiAlias = false };
        using var doc = PdfDocument.Open(File.ReadAllBytes(_path));
        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), options);
        int top = (int)(792 - row.PdfY - 11), bottom = (int)(792 - row.PdfY + 3), ink = 0;
        for (var y = top; y < bottom; y++)
            for (var x = 95; x < 260; x++)
            {
                var p = bitmap.GetPixel(x, y);
                if (p.Red < 128 && p.Green < 128 && p.Blue < 128) ink++;
            }
        return ink;
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task RedactionMode_RendersTheExtendedView_EvenWithTheToggleOff()
    {
        var (window, vm, viewer) = await OpenAsync();

        vm.IsExtendedContentViewEnabled.Should().BeFalse("the default view is the spec reading");
        viewer.ShowExtendedOptionalContent.Should().BeFalse();
        HiddenSecretInk(viewer).Should().Be(0, "§14.6 ignores the form's stray EMC, so the span stays hidden");

        vm.ToggleRedactionModeCommand.Execute().Subscribe();
        window.UpdateLayout();
        vm.IsRedactionMode.Should().BeTrue();
        vm.IsExtendedContentViewEnabled.Should().BeFalse("redaction mode does not change the user's choice");
        viewer.ShowExtendedOptionalContent.Should().BeTrue("redaction mode forces the extended view");
        HiddenSecretInk(viewer).Should().BeGreaterThan(50,
            "a reviewer marking redactions must see text MuPDF and Ghostscript show a recipient");

        vm.ToggleRedactionModeCommand.Execute().Subscribe();
        window.UpdateLayout();
        viewer.ShowExtendedOptionalContent.Should().BeFalse("leaving redaction mode returns to the user's choice");
        HiddenSecretInk(viewer).Should().Be(0);
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task TheViewMenuToggle_RendersTheExtendedView_AndRedactionModeKeepsIt()
    {
        var (window, vm, viewer) = await OpenAsync();
        var item = window.GetLogicalDescendants().OfType<global::Avalonia.Controls.MenuItem>()
            .Single(m => m.Name == "ViewExtendedContentMenuItem");

        item.Command!.Execute(null);
        window.UpdateLayout();
        vm.IsExtendedContentViewEnabled.Should().BeTrue();
        viewer.ShowExtendedOptionalContent.Should().BeTrue("the toggle must reach the viewer");
        HiddenSecretInk(viewer).Should().BeGreaterThan(50);

        vm.ToggleRedactionModeCommand.Execute().Subscribe();
        vm.ToggleRedactionModeCommand.Execute().Subscribe();
        window.UpdateLayout();
        viewer.ShowExtendedOptionalContent.Should().BeTrue("entering and leaving redaction mode keeps the user's choice");
    }
}
