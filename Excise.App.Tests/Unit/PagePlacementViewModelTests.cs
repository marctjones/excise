using System;
using System.Collections.Generic;
using System.IO;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// The click-to-place frame (#2586) without a window: following, dropping, moving, resizing and
/// nudging, on an upright and a turned page, and that nothing is written before it is finished.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class PagePlacementViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-2586-{Guid.NewGuid():N}");

    public PagePlacementViewModelTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private sealed record Setup(PlacementActions Placing, DocumentLifecycle Lifecycle, PdfDocument Document, List<(int Page, PdfRectangle Rect)> Written)
    {
        public int Cancelled { get; set; }
    }

    private Setup Open(int rotation = 0, bool repeats = false, (int, PdfRectangle)? startAt = null, double width = 100, double height = 40)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "A page to sign");
        var service = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        service.LoadDocument(path);
        var document = service.GetCurrentDocument()!;
        document.GetPage(1).Rotation = rotation;

        var lifecycle = new DocumentLifecycle();
        var setup = new Setup(new PlacementActions(service, lifecycle), lifecycle, document, new());
        setup.Placing.Begin(new PlacementRequest("signature", null, width, height, (page, rect) => setup.Written.Add((page, rect)))
        {
            Cancelled = () => setup.Cancelled++,
            Repeats = repeats,
            StartAt = startAt,
        }, 1);
        return setup;
    }

    private static void ShouldBe(PdfRectangle actual, double left, double bottom, double right, double top)
    {
        actual.Left.Should().BeApproximately(left, 0.001);
        actual.Bottom.Should().BeApproximately(bottom, 0.001);
        actual.Right.Should().BeApproximately(right, 0.001);
        actual.Top.Should().BeApproximately(top, 0.001);
    }

    [FixedAvaloniaFact]
    public void AClickPutsItDownCentredOnThePointer_AndTheNextClickWritesIt()
    {
        var s = Open();

        s.Placing.Placement!.PointerAt(1, 200, 300);
        s.Placing.ClickPage(1, 250, 400);
        s.Written.Should().BeEmpty("nothing is in the document until the frame is finished");
        s.Placing.ClickPage(1, 10, 10);

        s.Placing.Placement.Should().BeNull();
        var (page, rect) = s.Written.Should().ContainSingle().Subject;
        page.Should().Be(1);
        ShouldBe(rect, 200, 380, 300, 420);
        s.Cancelled.Should().Be(0);
    }

    /// <summary>On a page turned a quarter, an item 100 wide on screen is 100 tall in content space.</summary>
    [FixedAvaloniaTheory]
    [InlineData(90)]
    [InlineData(270)]
    public void OnATurnedPage_TheRectangleIsTurnedWithThePage(int rotation)
    {
        var s = Open(rotation);

        s.Placing.ClickPage(1, 250, 400);
        s.Placing.Finish();

        ShouldBe(s.Written[0].Rect, 230, 350, 270, 450);
    }

    /// <summary>With /Rotate 90 the screen's right is the content's up.</summary>
    [FixedAvaloniaFact]
    public void OnATurnedPage_AnArrowKeyMovesItTheWayItPoints()
    {
        var s = Open(90);
        s.Placing.ClickPage(1, 250, 400);

        s.Placing.Placement!.Nudge(right: 10, down: 0);
        s.Placing.Finish();

        ShouldBe(s.Written[0].Rect, 230, 360, 270, 460);
    }

    [FixedAvaloniaFact]
    public void DraggingTheFrameMovesIt_AndACornerResizesItInProportion()
    {
        var s = Open();
        s.Placing.ClickPage(1, 250, 400);
        var frame = s.Placing.Placement!;

        frame.BeginDrag(1, 210, 410, corner: null);
        frame.PointerAt(1, 230, 430);
        frame.EndDrag();
        ShouldBe(frame.ContentRect!.Value, 220, 400, 320, 440);

        // The bottom-right corner goes 100 pt further right; the top-left corner stays.
        frame.BeginDrag(1, 320, 400, PlacementCorner.BottomRight);
        frame.PointerAt(1, 420, 400);
        frame.EndDrag();
        ShouldBe(frame.ContentRect!.Value, 220, 360, 420, 440);

        frame.PointerAt(1, 50, 50);
        ShouldBe(frame.ContentRect!.Value, 220, 360, 420, 440);
    }

    [FixedAvaloniaFact]
    public void ItStaysOnThePage_AndNeverShrinksToNothing()
    {
        var s = Open();
        s.Placing.ClickPage(1, -500, -500);
        var frame = s.Placing.Placement!;
        var box = s.Document.GetPage(1).EffectiveCropBox;

        frame.ContentRect!.Value.Left.Should().BeApproximately(box.Left, 0.001);
        frame.ContentRect!.Value.Bottom.Should().BeApproximately(box.Bottom, 0.001);

        for (var i = 0; i < 100; i++)
            frame.ScaleBy(0.5);
        frame.Height.Should().BeApproximately(PagePlacementViewModel.MinimumSide, 0.001);
        for (var i = 0; i < 100; i++)
            frame.ScaleBy(2);
        frame.Width.Should().BeLessThanOrEqualTo(box.Width + 0.001);
        (frame.Width / frame.Height).Should().BeApproximately(2.5, 0.001);
    }

    [FixedAvaloniaFact]
    public void EscapeAndDeleteDropIt_AndClosingTheDocumentToo()
    {
        foreach (var drop in new Action<Setup>[] { s => s.Placing.Escape(), s => s.Placing.Delete(), s => s.Lifecycle.RaiseClosing() })
        {
            var s = Open();
            s.Placing.ClickPage(1, 250, 400);
            drop(s);
            s.Placing.Placement.Should().BeNull();
            s.Written.Should().BeEmpty();
            s.Cancelled.Should().Be(1);
        }
    }

    [FixedAvaloniaFact]
    public void ASaveWritesOneThatIsDown_AndDropsOneStillOnThePointer()
    {
        var down = Open();
        down.Placing.ClickPage(1, 250, 400);
        ((ISaveParticipant)down.Placing).PrepareForSave(down.Document).Should().BeTrue();
        down.Written.Should().HaveCount(1);

        var following = Open();
        ((ISaveParticipant)following.Placing).PrepareForSave(following.Document).Should().BeFalse();
        following.Written.Should().BeEmpty();
        following.Placing.Placement.Should().BeNull();
    }

    [FixedAvaloniaFact]
    public void AToolThatRepeats_WritesOneAtEachFurtherClick_AndEscapeKeepsTheLast()
    {
        var s = Open(repeats: true);
        s.Placing.ClickPage(1, 100, 100);
        s.Placing.ClickPage(1, 200, 200);
        s.Placing.ClickPage(1, 300, 300);
        s.Written.Should().HaveCount(2);

        s.Placing.Delete();
        s.Placing.Placement!.IsPlaced.Should().BeFalse("Delete drops this one and the tool goes on");
        s.Placing.ClickPage(1, 400, 400);
        s.Placing.Escape();

        s.Placing.Placement.Should().BeNull();
        s.Written.Should().HaveCount(3);
        ShouldBe(s.Written[2].Rect, 350, 380, 450, 420);
    }

    [FixedAvaloniaTheory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    public void StartingOnARectangle_OpensPutDownThere(int rotation)
    {
        var rect = new PdfRectangle(100, 200, 180, 230);
        var s = Open(rotation, startAt: (1, rect));

        s.Placing.Placement!.IsPlaced.Should().BeTrue();
        s.Placing.Finish();

        ShouldBe(s.Written[0].Rect, 100, 200, 180, 230);
    }
}
