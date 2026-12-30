using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Excise.Annotations;
using Excise.App.Controls;
using Excise.App.Services;
using Excise.App.SingleView;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Content;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Excise.Forms;
using Excise.Objects.Primitives;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static Excise.App.Tests.UI.SingleMainViewPagesAndFindTests;

namespace Excise.App.Tests.UI;

/// <summary>#2693: signing a form without fields on the phone, and adding text and marks to it.</summary>
[Collection("AvaloniaTests")]
public sealed class SingleMainViewSigningTests : IDisposable
{
    public SingleMainViewSigningTests() => ClearStore();

    public void Dispose() => ClearStore();

    private static void ClearStore()
    {
        if (Directory.Exists(AppPaths.SignaturesDir))
            Directory.Delete(AppPaths.SignaturesDir, recursive: true);
    }

    private static Action<string> Form(int rotation = 0, bool withField = false) => path =>
    {
        using var document = PdfDocument.CreateNew();
        var page = document.Pages.AddBlank();
        using (var g = page.GetGraphics())
        {
            g.DrawString("Client intake form", PdfFont.Helvetica(16), PdfBrush.Black, 72, 700);
            g.DrawLine(72, 300, 372, 300, new PdfPen(PdfColor.Black, 1));
            g.DrawString("Signature", PdfFont.Helvetica(10), PdfBrush.Black, 72, 288);
        }
        page.Rotation = rotation;
        if (withField)
            document.AddTextField(1, new PdfRectangle(72, 500, 300, 520), "name");
        document.Pages.AddBlank().Rotation = rotation;
        document.Save(path);
    };

    private static PdfAnnotation[] Added(MainWindowViewModel vm, PdfAnnotationSubtype kind) =>
        Enumerable.Range(1, vm.PdfCoreDocument!.PageCount).SelectMany(p => vm.PdfCoreDocument.GetPage(p).GetAnnotations())
            .Where(a => a.Subtype == kind).ToArray();

    private static void Finger(Window window, SingleMainView view, Point from, Vector by)
    {
        var start = view.TranslatePoint(from, window)!.Value;
        var finger = window.TouchBegin(start);
        window.TouchMove(finger, start + (by / 2));
        window.TouchMove(finger, start + by);
        window.TouchEnd(finger, start + by);
    }

    private static Task<bool> FrameShows(Window window, SingleMainView view) =>
        UiWait.UntilAsync(() => view.Frame.IsVisible && view.PlacementBar.IsVisible && !view.Panels.IsVisible, window);

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TheFirstTime_TheSignatureIsDrawn_LandsOnTheLine_IsMovedAndResized_AndIsSaved()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(Form());
        await TapAsync(window, () => ButtonWith(view.BottomBar, "Sign"));
        await TapAsync(window, () => Named(view.Panels, "Add Signature"));
        SignaturePad? pad = null;
        (await UiWait.UntilAsync(() => (pad = view.Panels.GetVisualDescendants().OfType<SignaturePad>().FirstOrDefault()) is { Bounds.Width: > 0 }, window))
            .Should().BeTrue();
        for (var stroke = 0; stroke < 2; stroke++)
            Finger(window, view, pad!.TranslatePoint(new Point(60 + (stroke * 80), 40), view)!.Value, new Vector(60, 80));
        ((NewSignatureDialogViewModel)view.Panels.GetVisualDescendants().OfType<NewSignaturePanel>().Single().DataContext!)
            .Strokes.Should().HaveCount(2, "the finger draws and does not scroll the panel");
        await TapAsync(window, () => ButtonWith(view.Panels, "Save and Place"));

        (await FrameShows(window, view)).Should().BeTrue();
        var placed = vm.Placing.Placement!.ContentRect!.Value;
        placed.Left.Should().BeApproximately(72, 1);
        placed.Bottom.Should().BeInRange(285, 300, "it stands on the line");

        var scale = view.Viewer.GetViewerPositionForPageRect(1, new PdfRectangle(0, 0, 100, 100))!.Value.Width / 100;
        Finger(window, view, view.Frame.Outline.Center, new Vector(20, -30));
        var moved = vm.Placing.Placement.ContentRect!.Value;
        (moved.Left - placed.Left).Should().BeApproximately(20 / scale, 1);
        (moved.Bottom - placed.Bottom).Should().BeApproximately(30 / scale, 1);
        moved.Width.Should().BeApproximately(placed.Width, 0.01);

        // The middle of the dot, and then outside it, where most of a fingertip is.
        foreach (var beside in new[] { 0, 15 })
        {
            var before = vm.Placing.Placement.ContentRect!.Value;
            Finger(window, view, view.Frame.Outline.BottomRight + new Vector(beside, beside), new Vector(30, 10));
            var after = vm.Placing.Placement.ContentRect!.Value;
            (after.Width - before.Width).Should().BeApproximately(30 / scale, 1);
            (after.Width / after.Height).Should().BeApproximately(before.Width / before.Height, 0.01);
            after.Left.Should().BeApproximately(before.Left, 0.01);
            after.Top.Should().BeApproximately(before.Top, 0.01);
        }
        var final = vm.Placing.Placement.ContentRect!.Value;

        await TapAsync(window, () => ButtonWith(view.PlacementBar, "Done"));
        view.Frame.IsVisible.Should().BeFalse();
        view.PlacementBar.IsVisible.Should().BeFalse();
        var copy = Path.Combine(Directory.CreateTempSubdirectory("excise-signing-").FullName, "signed.pdf");
        vm.PickSavePdfPathOverride = () => Task.FromResult<string?>(copy);
        await vm.SaveFileCommand.Execute();
        using var saved = PdfDocument.Open(File.ReadAllBytes(copy));
        var signature = saved.GetPage(1).GetAnnotations().Single(PdfSignaturePictures.IsSignaturePicture);
        signature.Rect.Normalize().Left.Should().BeApproximately(final.Left, 0.01);
        signature.Rect.Normalize().Width.Should().BeApproximately(final.Width, 0.01);

        await TapAsync(window, () => ButtonWith(view.BottomBar, "Sign"));
        await TapAsync(window, () => Named(view.Panels, "My Signature"));
        (await FrameShows(window, view)).Should().BeTrue("it is kept");
        vm.Placing.Placement!.ContentRect!.Value.Bottom.Should().NotBeInRange(285, 300, "the line has a signature already");
        window.Close();
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(0)]
    [InlineData(90)]
    public async Task Text_IsTyped_MadeLarger_AndStaysUpright(int rotation)
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(Form(rotation));
        await TapAsync(window, () => ButtonWith(view.BottomBar, "Sign"));
        await TapAsync(window, () => Named(view.Panels, "Text"));
        (await UiWait.UntilAsync(() => window.FocusManager?.GetFocusedElement() is TextBox, window)).Should().BeTrue();
        window.KeyTextInput("語");
        ButtonWith(view.Panels, "Place")!.IsEnabled.Should().BeFalse("the font has no such letter");
        ((TextBox)window.FocusManager!.GetFocusedElement()!).Text = "48 Harbor Road\nMillbrook";
        await TapAsync(window, () => ButtonWith(view.Panels, "Place"));
        (await FrameShows(window, view)).Should().BeTrue();
        var width = vm.Placing.Placement!.Width;
        width.Should().BeGreaterThan(vm.Placing.Placement.Height * 2, "two short lines, as the page is seen");

        Finger(window, view, view.Frame.Outline.BottomRight, new Vector(60, 20));
        var larger = vm.Placing.Placement.Width / width;
        larger.Should().BeGreaterThan(1.2);
        await TapAsync(window, () => ButtonWith(view.PlacementBar, "Done"));

        var text = Added(vm, PdfAnnotationSubtype.FreeText).Should().ContainSingle().Subject;
        text.Contents.Should().Be("48 Harbor Road\nMillbrook");
        var appearance = (PdfStream)vm.PdfCoreDocument!.Resolve(((PdfDictionary)vm.PdfCoreDocument.Resolve(text.RawDictionary["AP"]))["N"]);
        appearance.ContainsKey("Matrix").Should().Be(rotation == 90);
        var drawn = System.Text.Encoding.Latin1.GetString(appearance.DecodedData);
        drawn.Split("Tj").Length.Should().Be(3, "each line is still one line: " + drawn);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AMark_GoesWhereThePageIsTapped_ThePageStillScrolls_AndNoFieldIsEntered()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(Form(withField: true));
        async Task PlaceCheck()
        {
            await TapAsync(window, () => ButtonWith(view.BottomBar, "Sign"));
            await TapAsync(window, () => Named(view.Panels, "Check"));
            (await FrameShows(window, view)).Should().BeTrue();
        }
        Point At(double x, double y) =>
            view.Viewer.GetViewerPositionForPageRect(1, new PdfRectangle(x - 5, y - 5, x + 5, y + 5))!.Value.Center + view.Viewer.Bounds.Position;

        await PlaceCheck();
        view.Frame.Outline.Height.Should().BeGreaterThanOrEqualTo(48, "a check mark is smaller than a fingertip");
        Finger(window, view, At(100, 510), default); // in the text field, out of reach of the frame
        await UiWait.UntilAsync(() => false, window, TimeSpan.FromMilliseconds(700));
        view.FormBar.IsVisible.Should().BeFalse();
        view.Bars.IsVisible.Should().BeTrue("the tap was for the mark");
        var mark = vm.Placing.Placement!.ContentRect!.Value;
        ((mark.Left + mark.Right) / 2).Should().BeApproximately(100, 1);
        ((mark.Bottom + mark.Top) / 2).Should().BeApproximately(510, 1);

        var frame = view.Frame.Outline;
        Finger(window, view, At(250, 300), new Vector(0, -150));
        (await UiWait.UntilAsync(() => view.Frame.Outline.Top < frame.Top - 50, window)).Should().BeTrue("the frame goes with its page");
        vm.Placing.Placement.ContentRect.Should().Be(mark);

        SingleMainViewTests.PressBack(window).Should().BeTrue();
        view.Frame.IsVisible.Should().BeFalse();
        vm.IsDocumentLoaded.Should().BeTrue();
        Added(vm, PdfAnnotationSubtype.Stamp).Should().BeEmpty("Back is Cancel");
        view.Viewer.OnlyScrolls.Should().BeFalse();

        await PlaceCheck();
        await TapAsync(window, () => ButtonWith(view.PlacementBar, "Done"));
        Added(vm, PdfAnnotationSubtype.Stamp).Should().ContainSingle();

        ButtonWith(view.TopBar, "Save")!.IsVisible.Should().BeTrue();
        await PlaceCheck();
        ButtonWith(view.TopBar, "Save")!.IsVisible.Should().BeFalse("it would leave out the mark being placed");
        await TapAsync(window, () => Named(view.TopBar, "Close Document"));
        view.Frame.IsVisible.Should().BeFalse("the arrow is Back");
        vm.IsDocumentLoaded.Should().BeTrue();
        Added(vm, PdfAnnotationSubtype.Stamp).Should().ContainSingle();
        vm.Placing.Placement.Should().BeNull("one at a time");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task EditSignatures_ShowsTheSaved_AndGoesBackToThePanel()
    {
        var store = new SignatureStore(NullLogger<SignatureStore>.Instance);
        store.Add(SignaturePictures.FromStrokes([[new Point(10, 10), new Point(60, 30)]], NewSignatureDialogViewModel.BlueInk)!, "Work", initials: true);
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(Form());
        await TapAsync(window, () => ButtonWith(view.BottomBar, "Sign"));
        Named(view.Panels, "My Initials").Should().NotBeNull();
        await TapAsync(window, () => ButtonWith(view.Panels, "Edit Signatures"));
        await TapAsync(window, () => Named(view.Panels, "Delete Work"));
        await TapAsync(window, () => Named(view.Panels, "Delete Work for good"));
        SingleMainViewTests.PressBack(window).Should().BeTrue();
        (await UiWait.UntilAsync(() => Named(view.Panels, "Add Initials") != null, window)).Should().BeTrue();
        vm.IsDocumentLoaded.Should().BeTrue();
        window.Close();
    }
}
