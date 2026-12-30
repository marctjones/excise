using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.Annotations;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Rendering;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>Annotate ▸ Stamp ▸ Check, Cross, Dot and Today's Date (#2588).</summary>
[Collection("AvaloniaTests")]
public sealed class QuickMarkTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("excise-mark-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<MainWindowViewModel> OpenAsync(int rotation = 0)
    {
        var source = Path.Combine(_dir, $"{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "A form without fields");
        using (var document = PdfDocument.Open(File.ReadAllBytes(source)))
        {
            document.GetPage(1).Rotation = rotation;
            File.WriteAllBytes(source, document.SaveToBytes());
        }
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        await vm.LoadDocumentAsync(source);
        return vm;
    }

    private static PdfAnnotation[] MarksOn(MainWindowViewModel vm) => vm.PdfCoreDocument!.GetPage(1).GetAnnotations().ToArray();

    [FixedAvaloniaTheory]
    [InlineData("Check")]
    [InlineData("Cross")]
    [InlineData("Dot")]
    [InlineData("Date")]
    public async Task EachClick_PlacesOne_UntilEscape_AndUndoTakesThemBackOneByOne(string mark)
    {
        var vm = await OpenAsync();

        await vm.QuickMarks.PlaceQuickMarkCommand.Execute(mark);
        vm.Placing.ClickPage(1, 200, 400);
        vm.Placing.ClickPage(1, 300, 400);
        vm.Placing.Placement.Should().NotBeNull("the tool stays on");
        vm.Placing.Escape();

        vm.Placing.Placement.Should().BeNull();
        MarksOn(vm).Should().HaveCount(2).And.OnlyContain(a =>
            a.Subtype == PdfAnnotationSubtype.Stamp && !a.RawDictionary.ContainsKey("T"));
        MarksOn(vm).Select(a => Math.Round((a.Rect.Left + a.Rect.Right) / 2)).Should().Equal(200, 300);
        PdfSignaturePictures.IsSignaturePicture(MarksOn(vm)[0]).Should().BeFalse("a flattened copy leaves it alone");

        await vm.History.UndoCommand.Execute();
        MarksOn(vm).Should().ContainSingle();
        await vm.History.UndoCommand.Execute();
        MarksOn(vm).Should().BeEmpty();
        await vm.History.RedoCommand.Execute();
        MarksOn(vm).Should().ContainSingle();
    }

    [FixedAvaloniaFact]
    public async Task TheNextMark_StartsAtTheLastSize_InAnotherWindowToo()
    {
        var vm = await OpenAsync();
        await vm.QuickMarks.PlaceQuickMarkCommand.Execute("Check");
        vm.Placing.ClickPage(1, 200, 400);
        var frame = vm.Placing.Placement!;
        var before = frame.Width;
        frame.BeginDrag(1, 200 + before / 2, 400 - before / 2, PlacementCorner.BottomRight);
        frame.PointerAt(1, 200 + before / 2 + 10, 400 - before / 2 - 10);
        frame.EndDrag();
        var size = frame.Width;
        size.Should().BeGreaterThan(before);
        vm.Placing.Escape();

        var other = await OpenAsync();
        await other.QuickMarks.PlaceQuickMarkCommand.Execute("Cross");

        other.Placing.Placement!.Width.Should().BeApproximately(size, 0.01);
        other.Placing.Cancel();
    }

    /// <summary>A check mark's long arm ends at the top right as the page is seen, on a turned page too.</summary>
    [FixedAvaloniaTheory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void ACheckMark_IsUprightOnATurnedPage(int rotation)
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(100, 100);
        document.GetPage(1).Rotation = rotation;
        document.AddQuickMark(1, new(0, 0, 100, 100), PdfQuickMark.Check, "Check mark");

        using var page = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 72 });

        page.GetPixel(86, 16).Red.Should().BeLessThan(100, "the long arm ends at the top right");
        page.GetPixel(14, 16).Red.Should().BeGreaterThan(200);
        page.GetPixel(86, 84).Red.Should().BeGreaterThan(200);
        page.GetPixel(14, 84).Red.Should().BeGreaterThan(200);
    }

    [Theory]
    [InlineData("en-US", "12/3/2026")]
    [InlineData("en-GB", "03/12/2026")]
    [InlineData("de-DE", "03.12.2026")]
    [InlineData("bg-BG", "3.12.2026")]
    public void TheDate_IsTheComputersShortOne_WithoutWhatThePdfFontCannotDraw(string culture, string expected) =>
        QuickMarkActions.DateText(new DateTime(2026, 12, 3), CultureInfo.GetCultureInfo(culture)).TrimEnd('.').Should().Be(expected);
}
