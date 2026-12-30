using Excise.App.Services;
using Excise.Core.Document;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// Signature pictures live in <see cref="SignatureActions"/> (#2814). The views
/// and the macOS menu bind to them directly; here is what they need from the window.
/// </summary>
internal partial class MainWindowViewModel : ISignatureHost
{
    /// <summary>Pictures of the user's signature (#2587).</summary>
    public SignatureActions Signatures { get; private set; }

    /// <summary>What to do with a picture dropped on a page (#2462).</summary>
    internal PictureDropActions PictureDrop { get; private set; }

    /// <summary>Annotate ▸ Stamp ▸ Check, Cross, Dot, Today's Date (#2588).</summary>
    public QuickMarkActions QuickMarks { get; private set; }

    /// <inheritdoc cref="SignatureActions.ContextMenuAnnotationIsSignature"/>
    public bool ContextMenuAnnotationIsSignature => Signatures.ContextMenuAnnotationIsSignature;

    void ISignatureHost.RedrawPages() => RequestViewerRenderRefresh();

    Task ISignatureHost.BeginPlacementAsync(PlacementRequest request, int? pageNumber) => BeginPlacementAsync(request, pageNumber);

    bool ISignatureHost.HasFormFields => FormFields.HasFormFields;

    Func<int, IReadOnlyList<PdfField>> ISignatureHost.FormFieldsForPage => FormFields.FormFieldsForPage;
}
