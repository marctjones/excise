using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Styling;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Xunit;
using Excise.App.ViewModels;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2831, #2832: with some system fonts the box that says a document has changed is taller than the rest of the
/// status bar. The bar grew when it appeared, and the page moved under the reader.
/// </summary>
[Collection("AvaloniaTests")]
public class StatusBarHeightTests
{
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ThePageKeepsItsHeight_WhenTheSavedStateAppears()
    {
        var dir = Directory.CreateTempSubdirectory("excise-status-bar-").FullName;
        var source = Path.Combine(dir, "in.pdf");
        TestPdfGenerator.CreateMultiPagePdf(source, pageCount: 1);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow(new InMemorySettingsStore()) { DataContext = vm, Width = 1280, Height = 900 };
        // Stands in for a font with tall lines, whatever this machine has.
        foreach (var name in new[] { "state-indicator-text", "state-indicator-glyph" })
            window.Styles.Add(new Style(x => x.OfType<TextBlock>().Class(name)) { Setters = { new Setter(TextBlock.LineHeightProperty, 30.0) } });
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(source);
            await AnnotationPlacementAccuracyTests.WaitForIdleLayout(window);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            var indicator = window.FindControl<Border>("ChangesStateIndicator")!;
            indicator.IsEffectivelyVisible.Should().BeFalse();
            var before = viewer.Bounds.Height;

            await vm.SaveFileAsAsync(Path.Combine(dir, "out.pdf"));
            await AnnotationPlacementAccuracyTests.WaitForIdleLayout(window);

            indicator.IsEffectivelyVisible.Should().BeTrue();
            indicator.Bounds.Height.Should().BeGreaterThan(30);
            viewer.Bounds.Height.Should().Be(before);
        }
        finally
        {
            window.Close();
            Directory.Delete(dir, recursive: true);
        }
    }
}
