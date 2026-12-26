using Excise.App.Services;
using Excise.Core.Document;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// Signature pictures live in <see cref="SignatureActions"/> (#2814). These members forward
/// under their original names, so bindings and tests are unchanged.
/// </summary>
internal partial class MainWindowViewModel : ISignatureHost
{
    /// <summary>Pictures of the user's signature (#2587).</summary>
    internal SignatureActions Signatures { get; private set; }

    /// <summary>What to do with a picture dropped on a page (#2462).</summary>
    internal PictureDropActions PictureDrop { get; private set; }

    /// <inheritdoc cref="SignatureActions.PlaceSignatureCommand"/>
    public ReactiveCommand<Unit, Unit> PlaceSignatureCommand => Signatures.PlaceSignatureCommand;

    /// <inheritdoc cref="SignatureActions.PlaceInitialsCommand"/>
    public ReactiveCommand<Unit, Unit> PlaceInitialsCommand => Signatures.PlaceInitialsCommand;

    /// <inheritdoc cref="SignatureActions.ManageSignaturesCommand"/>
    public ReactiveCommand<Unit, Unit> ManageSignaturesCommand => Signatures.ManageSignaturesCommand;

    /// <inheritdoc cref="SignatureActions.MoveContextSignatureCommand"/>
    public ReactiveCommand<Unit, Unit> MoveContextSignatureCommand => Signatures.MoveContextSignatureCommand;

    /// <summary>Annotate ▸ Stamp ▸ Check, Cross, Dot, Today's Date (#2588).</summary>
    internal QuickMarkActions QuickMarks { get; private set; }

    /// <inheritdoc cref="QuickMarkActions.PlaceQuickMarkCommand"/>
    public ReactiveCommand<string, Unit> PlaceQuickMarkCommand => QuickMarks.PlaceQuickMarkCommand;

    /// <inheritdoc cref="SignatureActions.ContextMenuAnnotationIsSignature"/>
    public bool ContextMenuAnnotationIsSignature => Signatures.ContextMenuAnnotationIsSignature;

    /// <inheritdoc cref="SignatureActions.UnsignedSignatureFieldAt"/>
    internal PdfField? UnsignedSignatureFieldAt(int pageNumber, double pdfX, double pdfY) =>
        Signatures.UnsignedSignatureFieldAt(pageNumber, pdfX, pdfY);

    /// <inheritdoc cref="SignatureActions.PlaceSignatureInFieldAsync"/>
    internal Task PlaceSignatureInFieldAsync(int pageNumber, PdfField field) =>
        Signatures.PlaceSignatureInFieldAsync(pageNumber, field);

    void ISignatureHost.RedrawPages() => RequestViewerRenderRefresh();

    Task ISignatureHost.BeginPlacementAsync(PlacementRequest request, int? pageNumber) => BeginPlacementAsync(request, pageNumber);

    bool ISignatureHost.HasFormFields => HasFormFields;

    Func<int, IReadOnlyList<PdfField>> ISignatureHost.FormFieldsForPage => FormFieldsForPage;

    PdfAnnotation? ISignatureHost.ContextMenuAnnotation => ContextMenuAnnotation;

    int ISignatureHost.ContextMenuPageNumber => ContextMenuPageNumber;
}
