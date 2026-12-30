using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Annotations;
using Excise.App.Controls;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>Place My Signature, the two signature windows and Move or Resize (#2587).</summary>
[Collection("AvaloniaTests")]
public sealed class SignaturePictureTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("excise-signature-").FullName;
    private readonly ShownWindowTracker _windows = new();
    private readonly SignatureStore _store = new(NullLogger<SignatureStore>.Instance);
    private static readonly PdfRectangle SignatureBox = new(100, 100, 300, 140);

    public SignaturePictureTests() => ClearStore();

    public void Dispose()
    {
        _windows.Dispose();
        ClearStore();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private static void ClearStore()
    {
        if (Directory.Exists(AppPaths.SignaturesDir))
            Directory.Delete(AppPaths.SignaturesDir, recursive: true);
    }

    private static DecodedStampImage Picture() =>
        SignaturePictures.FromStrokes([[new Point(10, 10), new Point(60, 30), new Point(110, 10)]], NewSignatureDialogViewModel.BlueInk)!;

    private async Task<MainWindowViewModel> OpenAsync(IDialogPresenter? dialogs = null, int rotation = 0, bool signatureField = false)
    {
        var source = Path.Combine(_dir, $"{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "A page to sign");
        using (var document = PdfDocument.Open(File.ReadAllBytes(source)))
        {
            document.GetPage(1).Rotation = rotation;
            if (signatureField)
                document.AddSignatureField(1, SignatureBox, "Buyer");
            File.WriteAllBytes(source, document.SaveToBytes());
        }
        var vm = MainWindowViewModelTestFactory.Create(dialogPresenter: dialogs, thumbnailPrewarmEnabled: false);
        await vm.LoadDocumentAsync(source);
        return vm;
    }

    private static PdfAnnotation? SignatureOn(MainWindowViewModel vm) =>
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations().SingleOrDefault(PdfSignaturePictures.IsSignaturePicture);

    [FixedAvaloniaTheory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task TheUsualSignature_IsPlacedUpright_WithoutAWindow_AndUndoRemovesIt(int rotation)
    {
        var picture = Picture();
        _store.Add(picture, "Mine", initials: false);
        var vm = await OpenAsync(new Presenter(_ => throw new InvalidOperationException("no window is needed")), rotation);

        await vm.Signatures.PlaceSignatureCommand.Execute();
        vm.Placing.ClickPage(1, 300, 400);
        vm.Placing.Finish().Should().BeTrue();

        var placed = SignatureOn(vm)!;
        placed.RawDictionary.ContainsKey("T").Should().BeFalse("no author is written");
        var rect = placed.Rect.Normalize();
        var aspect = rotation is 90 or 270 ? rect.Height / rect.Width : rect.Width / rect.Height;
        aspect.Should().BeApproximately((double)picture.Width / picture.Height, 0.01);
        PdfSignaturePictures.ReadPicture(vm.PdfCoreDocument!, placed)!.UprightAt.Should().Be(rotation);
        // The appearance, once turned, is the size of /Rect. Preview draws a stretched turned one wrongly.
        var appearance = (PdfStream)vm.PdfCoreDocument!.Resolve(
            ((PdfDictionary)vm.PdfCoreDocument.Resolve(placed.RawDictionary.GetOptional("AP")!)).GetOptional("N")!);
        var bbox = (PdfArray)appearance["BBox"];
        var sideways = rotation is 90 or 270;
        bbox.GetDirectNumber(2).Should().BeApproximately(sideways ? rect.Height : rect.Width, 0.001);
        bbox.GetDirectNumber(3).Should().BeApproximately(sideways ? rect.Width : rect.Height, 0.001);
        _store.Usual(initials: false)!.LastWidth.Should().BeGreaterThan(0);

        await vm.History.UndoCommand.Execute();
        SignatureOn(vm).Should().BeNull();
        await vm.History.RedoCommand.Execute();
        SignatureOn(vm).Should().NotBeNull();
    }

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheFirstTime_TheNewSignatureWindowOpens_AndKeepsItOnlyWhenAsked(bool keep)
    {
        var vm = await OpenAsync(new Presenter(dialog =>
        {
            var made = (NewSignatureDialogViewModel)dialog;
            made.SelectedTab = NewSignatureDialogViewModel.TypeTab;
            made.TypedText = "Ann Example";
            made.KeepsForNextTime = keep;
            made.ConfirmText.Should().Be(keep ? "Save and Place" : "Place");
            made.CanConfirm.Should().BeTrue();
            made.ConfirmCommand.Execute().Subscribe();
        }));

        await vm.Signatures.PlaceSignatureCommand.Execute();

        vm.Placing.Placement.Should().NotBeNull();
        _store.List().Select(s => s.Name).Should().Equal(keep ? ["Ann Example"] : []);
        vm.Placing.Cancel();
    }

    [FixedAvaloniaFact]
    public async Task CancellingTheWindow_PlacesAndSavesNothing()
    {
        var vm = await OpenAsync(new Presenter(dialog => ((NewSignatureDialogViewModel)dialog).CancelCommand.Execute().Subscribe()));
        await vm.Signatures.PlaceInitialsCommand.Execute();
        vm.Placing.Placement.Should().BeNull();
        _store.List().Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task MoveOrResize_ChangesOnlyTheRectangle_AndShowsItOnceMeanwhile()
    {
        _store.Add(Picture(), "Mine", initials: false);
        var vm = await OpenAsync();
        await vm.Signatures.PlaceSignatureCommand.Execute();
        vm.Placing.ClickPage(1, 300, 400);
        vm.Placing.Finish();
        var placed = SignatureOn(vm)!;
        var before = placed.Rect.Normalize();
        var flags = placed.RawDictionary.GetDirectInt("F", 0);

        vm.ContextMenuPageNumber = 1;
        vm.ContextMenuAnnotation = placed;
        vm.ContextMenuAnnotationIsSignature.Should().BeTrue();
        await vm.Signatures.MoveContextSignatureCommand.Execute();
        vm.Placing.Placement!.ContentRect!.Value.Left.Should().BeApproximately(before.Left, 0.01);
        (SignatureOn(vm)!.RawDictionary.GetDirectInt("F", 0) & (int)PdfAnnotationFlags.Hidden).Should().NotBe(0, "the frame shows it");
        vm.Placing.Cancel();
        SignatureOn(vm)!.RawDictionary.GetDirectInt("F", 0).Should().Be(flags);
        SignatureOn(vm)!.Rect.Normalize().Should().Be(before);

        await vm.Signatures.MoveContextSignatureCommand.Execute();
        vm.Placing.Placement!.Nudge(25, 0);
        vm.Placing.Finish();
        var moved = SignatureOn(vm)!;
        moved.RawDictionary.GetDirectInt("F", 0).Should().Be(flags);
        moved.Rect.Normalize().Left.Should().BeApproximately(before.Left + 25, 0.01);

        await vm.History.UndoCommand.Execute();
        SignatureOn(vm)!.Rect.Normalize().Left.Should().BeApproximately(before.Left, 0.01);
    }

    [FixedAvaloniaFact]
    public async Task InAFormsSignatureBox_ItFitsTheBox_AndTheFieldStaysUnsigned()
    {
        _store.Add(Picture(), "Mine", initials: false);
        var vm = await OpenAsync(signatureField: true);
        vm.Signatures.UnsignedSignatureFieldAt(1, 50, 50).Should().BeNull();
        var field = vm.Signatures.UnsignedSignatureFieldAt(1, 200, 120)!;
        field.FullName.Should().Be("Buyer");

        MainWindow.SignatureFieldMenu(vm, 1, field).Items.Cast<MenuItem>().Select(i => i.Header)
            .Should().Equal("Place My _Signature", "Sign with _Certificate...");

        await vm.Signatures.PlaceSignatureInFieldAsync(1, field);
        vm.Placing.Finish().Should().BeTrue();

        var rect = SignatureOn(vm)!.Rect.Normalize();
        rect.Left.Should().BeGreaterThanOrEqualTo(SignatureBox.Left - 0.01);
        rect.Right.Should().BeLessThanOrEqualTo(SignatureBox.Right + 0.01);
        rect.Bottom.Should().BeGreaterThanOrEqualTo(SignatureBox.Bottom - 0.01);
        rect.Top.Should().BeLessThanOrEqualTo(SignatureBox.Top + 0.01);
        vm.Signatures.UnsignedSignatureFieldAt(1, 200, 120).Should().NotBeNull();
        _store.Usual(initials: false)!.LastWidth.Should().Be(0, "a form's box says nothing about the usual size");
    }

    [FixedAvaloniaTheory]
    [InlineData(0)]
    [InlineData(90)]
    public async Task AFlattenedCopy_FixesTheSignatureInPlace_AndTheOpenDocumentKeepsItMovable(int rotation)
    {
        _store.Add(Picture(), "Mine", initials: false);
        var vm = await OpenAsync(rotation: rotation);
        vm.CanSaveFlattenedCopy.Should().BeFalse("there is nothing to fix in place");
        await vm.Signatures.PlaceSignatureCommand.Execute();
        vm.Placing.ClickPage(1, 300, 400);
        vm.CanSaveFlattenedCopy.Should().BeTrue("a signature just put down counts");
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Should().BeEmpty();
        vm.PdfCoreDocument.AddStampAnnotation(1, new PdfRectangle(50, 50, 150, 90), "Approved");
        var output = Path.Combine(_dir, "flat.pdf");

        await vm.FormFields.SaveFlattenedFormCopyAsAsync(output);

        SignatureOn(vm).Should().NotBeNull("the open document keeps it");
        vm.CanSaveFlattenedCopy.Should().BeTrue();
        vm.FileState.HasUnsavedChanges.Should().BeTrue();
        using var copy = PdfDocument.Open(output);
        var page = copy.GetPage(1);
        page.GetAnnotations().Should().ContainSingle("the other stamp stays")
            .Which.RawDictionary.GetDirectStringOrNull("Subj").Should().NotBe(PdfSignaturePictures.Subject);
        page.Text.Should().Contain("A page to sign");

        using var shown = Draw(vm.PdfCoreDocument);
        using var sent = Draw(copy);
        shown.Pixels.Should().Contain(p => p.Blue > p.Red + 60, "the signature's ink is on the page");
        // The placement is written with fewer digits in page content, so an edge may round differently.
        shown.Pixels.Zip(sent.Pixels).Max(p => Math.Abs(p.First.Red - p.Second.Red)).Should().BeLessThan(8, "it looks the same");
    }

    private static SkiaSharp.SKBitmap Draw(PdfDocument document) =>
        new Excise.Rendering.SkiaRenderer().RenderPage(document.GetPage(1));

    [FixedAvaloniaFact]
    public async Task TheDrawTab_TakesStrokesFromThePointer()
    {
        var vm = new NewSignatureDialogViewModel(new NoFiles(), initials: false, placing: true);
        var window = _windows.Show(new NewSignatureDialog { DataContext = vm });
        await SettleAsync(window);
        var pad = window.FindControl<SignaturePad>("NewSignaturePad")!;
        var origin = pad.TranslatePoint(default, window)!.Value;

        vm.CanConfirm.Should().BeFalse();
        for (var stroke = 0; stroke < 2; stroke++)
        {
            window.MouseDown(origin + new Point(40, 40 + stroke * 30), MouseButton.Left);
            window.MouseMove(origin + new Point(90, 60 + stroke * 30));
            window.MouseUp(origin + new Point(90, 60 + stroke * 30), MouseButton.Left);
        }
        await SettleAsync(window);

        vm.Strokes.Should().HaveCount(2);
        vm.CanConfirm.Should().BeTrue();
        await vm.UndoStrokeCommand.Execute();
        vm.Strokes.Should().HaveCount(1);
        await vm.ClearStrokesCommand.Execute();
        vm.CanConfirm.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task TheSignaturesWindow_RenamesDeletesAndChoosesTheUsual()
    {
        _store.Add(Picture(), "One", initials: false);
        _store.Add(Picture(), "Two", initials: false);
        var vm = new SignaturesDialogViewModel(_store, canPlace: true);
        _windows.Show(new SignaturesDialog { DataContext = vm });

        vm.Items[1].Name = "Second";
        vm.Items[1].Name = " ";
        vm.Items[1].Name.Should().Be("Second", "an empty name is not taken");
        await vm.Items[1].MakeUsualCommand.Execute();
        vm.Items.Select(i => i.IsUsual).Should().Equal(false, true);

        await vm.Items[1].AskDeleteCommand.Execute();
        _store.List().Should().HaveCount(2, "the row asks first");
        await vm.Items[1].DeleteCommand.Execute();
        vm.Items.Should().ContainSingle().Which.IsUsual.Should().BeTrue();
        _store.List().Select(s => s.Name).Should().Equal("One");
    }

    private static async Task SettleAsync(Window window)
    {
        for (var i = 0; i < 4; i++) { await Task.Delay(30); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private sealed class Presenter(Action<object> answer) : IDialogPresenter
    {
        public bool HasOwner => true;

        public Task ShowDialogAsync(object dialogViewModel)
        {
            answer(dialogViewModel);
            return Task.CompletedTask;
        }

        public void ShowAbout() { }

        public void ShowKeyboardShortcuts(Excise.App.Models.KeyboardShortcutSheet sheet) { }

        public void ShowUserGuide(Excise.App.Models.UserGuide guide) { }
        public bool TryCloseInvoiceData() => false;
        public void ShowInvoiceData(Excise.App.Models.InvoiceReport report) { }
    }

    private sealed class NoFiles : IFilePicker
    {
        public Task<System.Collections.Generic.IReadOnlyList<string>> OpenFilesAsync(OpenFilesRequest request) =>
            Task.FromResult<System.Collections.Generic.IReadOnlyList<string>>([]);

        public Task<string?> SaveFileAsync(SaveFileRequest request) => Task.FromResult<string?>(null);

        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    }
}
