using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Primitives;
using ReactiveUI;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel : ISignatureHost
{
    /// <summary>Pictures of the user's signature (#2587).</summary>
    internal SignatureActions Signatures { get; }

    /// <summary>What to do with a picture dropped on a page (#2462).</summary>
    internal PictureDropActions PictureDrop { get; }

    public ReactiveCommand<Unit, Unit> PlaceSignatureCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> PlaceInitialsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ManageSignaturesCommand { get; private set; } = null!;

    /// <summary>Right-click ▸ Move or Resize, on a placed signature.</summary>
    public ReactiveCommand<Unit, Unit> MoveContextSignatureCommand { get; private set; } = null!;

    /// <summary>Annotate ▸ Stamp ▸ Check, Cross, Dot, Today's Date (#2588).</summary>
    internal QuickMarkActions QuickMarks { get; }

    /// <summary>Place marks of the kind named by the parameter (<see cref="PdfQuickMark"/>) until Escape.</summary>
    public ReactiveCommand<string, Unit> PlaceQuickMarkCommand { get; private set; } = null!;

    private void InitializeSignatureCommands()
    {
        PlaceQuickMarkCommand = ReactiveCommand.CreateFromTask<string>(mark => QuickMarks.PlaceAsync(System.Enum.Parse<PdfQuickMark>(mark)));
        PlaceSignatureCommand = ReactiveCommand.CreateFromTask(() => Signatures.PlaceAsync(initials: false));
        PlaceInitialsCommand = ReactiveCommand.CreateFromTask(() => Signatures.PlaceAsync(initials: true));
        ManageSignaturesCommand = ReactiveCommand.CreateFromTask(Signatures.ManageAsync);
        MoveContextSignatureCommand = ReactiveCommand.CreateFromTask(() =>
            ContextMenuAnnotationIsSignature && ContextMenuPageNumber >= 1
                ? Signatures.MoveOrResizeAsync(ContextMenuPageNumber, ContextMenuAnnotation!)
                : Task.CompletedTask);
    }

    /// <summary>Whether the right-clicked annotation is a signature picture.</summary>
    public bool ContextMenuAnnotationIsSignature =>
        _contextMenuAnnotation is { } annotation && PdfSignaturePictures.IsSignaturePicture(annotation);

    /// <summary>The unsigned signature field at a point of a page, or null.</summary>
    internal PdfField? UnsignedSignatureFieldAt(int pageNumber, double pdfX, double pdfY) =>
        HasFormFields
            ? FormFieldsForPage(pageNumber).FirstOrDefault(f =>
                f.FieldType == PdfFieldType.Signature
                && !f.RawDictionary.ContainsKey("V")
                && f.Rect?.Normalize() is { } r
                && pdfX >= r.Left && pdfX <= r.Right && pdfY >= r.Bottom && pdfY <= r.Top)
            : null;

    /// <summary>Put the usual signature picture in a form's signature box. The field stays unsigned.</summary>
    internal Task PlaceSignatureInFieldAsync(int pageNumber, PdfField field) =>
        field.Rect is { } box ? Signatures.PlaceAsync(initials: false, (pageNumber, box)) : Task.CompletedTask;

    void ISignatureHost.RedrawPages() => RequestViewerRenderRefresh();

    Task ISignatureHost.BeginPlacementAsync(PlacementRequest request, int? pageNumber) => BeginPlacementAsync(request, pageNumber);
}
