using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;

namespace Excise.Avalonia.Tests;

/// <summary>
/// Going to a far page of a document whose pages differ in size. The page list places a page it comes to by a
/// jump from the average height of those it had on screen, so another page stood there, white: it is drawn only
/// where its slot says it stands.
/// </summary>
public class MixedPageSizeNavigationTests
{
    [Theory]
    [InlineData(30, PdfPageSpread.Single)]
    [InlineData(57, PdfPageSpread.Single)]
    [InlineData(71, PdfPageSpread.Single)]
    [InlineData(57, PdfPageSpread.TwoPages)]
    public async Task AFarPage_StandsWhereItsSlotSays_AndIsDrawn(int target, PdfPageSpread spread) =>
        await HeadlessSessionGuard.Session().Dispatch(() =>
        {
            using var document = MixedSizes(71);
            var viewer = new PdfViewerControl { ViewMode = PdfViewMode.Continuous, PageSpread = spread };
            var window = new Window { Width = 900, Height = 700, Content = viewer };
            window.Show();
            viewer.Document = document;
            var view = viewer.ContinuousPart;
            RunUntil(window, () => IsDrawn(1));

            viewer.CurrentPage = target;
            RunUntil(window, () => IsDrawn(target));

            viewer.CurrentPage.Should().Be(target);
            IsDrawn(target).Should().BeTrue("the page gone to must not stay white");
            foreach (var slot in view.RealizedSlots())
            {
                var item = slot.Row is { } row ? row : (object)slot;
                view.ContinuousItems.ContainerFromItem(item)!.Bounds.Y.Should().BeApproximately(slot.TopDip, 1,
                    $"page {slot.PageNumber} is drawn and clicked where its slot stands");
            }
            window.Close();
            return true;

            bool IsDrawn(int page) => view.RealizedSlots().Any(s => s.PageNumber == page && s.Bitmap != null);
        }, TestContext.Current.CancellationToken);

    /// <summary>#2936: a window that gets narrower takes the second page away while it is being laid out.</summary>
    [Fact]
    public async Task APageLayoutChangedDuringALayout_IsShownAfterIt() =>
        await HeadlessSessionGuard.Session().Dispatch(() =>
        {
            using var document = MixedSizes(71);
            var viewer = new PdfViewerControl { ViewMode = PdfViewMode.Continuous };
            var window = new Window { Width = 900, Height = 700, Content = viewer };
            viewer.SizeChanged += (_, e) =>
                viewer.PageSpread = e.NewSize.Width > 800 ? PdfPageSpread.TwoPages : PdfPageSpread.Single;
            window.Show();
            viewer.Document = document;
            var view = viewer.ContinuousPart;
            viewer.CurrentPage = 57;
            RunUntil(window, () => IsDrawn(57));
            view.RealizedSlots().Should().OnlyContain(s => s.Row != null);

            foreach (var width in new[] { 500, 1000, 600, 900 })
            {
                window.Width = width;
                RunUntil(window, () => IsDrawn(57) && view.RealizedSlots().All(s => s.Row != null == width > 800));
                view.RealizedSlots().Should().NotBeEmpty().And.OnlyContain(s => s.Row != null == width > 800);
                viewer.CurrentPage.Should().Be(57);
                IsDrawn(57).Should().BeTrue();
            }
            window.Close();
            return true;

            bool IsDrawn(int page) => view.RealizedSlots().Any(s => s.PageNumber == page && s.Bitmap != null);
        }, TestContext.Current.CancellationToken);

    /// <summary>Putting the rows back in place must not take the focus from the field being filled in.</summary>
    [Fact]
    public async Task ZoomingOnAFarPage_LeavesTheReaderInTheField() =>
        await HeadlessSessionGuard.Session().Dispatch(() =>
        {
            using var document = MixedSizes(71);
            document.AddTextField(57, new PdfRectangle(72, 650, 300, 670), "name");
            var field = document.GetAcroForm()!.FindField("name")!;
            var viewer = new PdfViewerControl
            {
                ViewMode = PdfViewMode.Continuous,
                PageFormFieldsProvider = page => page == 57 ? [field] : [],
            };
            var window = new Window { Width = 900, Height = 700, Content = viewer };
            window.Show();
            viewer.Document = document;
            RunUntil(window, () => viewer.ContinuousPart.RealizedSlots().Any(s => s.Bitmap != null));
            viewer.CurrentPage = 57;
            TextBox? Box() => viewer.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(b => b.Tag == field);
            RunUntil(window, () => Box() != null);
            Box()!.Focus();

            foreach (var zoom in new[] { 1.4, 0.6, 1.0 })
            {
                viewer.ZoomLevel = zoom;
                RunUntil(window, () => false, tries: 20);
                (window.FocusManager!.GetFocusedElement() as TextBox)?.Tag
                    .Should().Be(field, $"at zoom {zoom}");
                viewer.CurrentPage.Should().Be(57);
            }
            window.Close();
            return true;
        }, TestContext.Current.CancellationToken);

    private static PdfDocument MixedSizes(int pages)
    {
        var document = PdfDocument.CreateNew();
        for (var page = 1; page <= pages; page++)
        {
            if (page % 7 == 4) document.Pages.AddBlank(792, 612);
            else document.Pages.AddBlank(612, 792);
        }
        return document;
    }

    private static void RunUntil(Window window, Func<bool> done, int tries = 400)
    {
        for (var i = 0; i < tries; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            if (done())
                return;
            Thread.Sleep(5);
        }
    }
}
