using Excise.Core.Document;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="DocumentPermissionGate"/> needs from the window's view-model: the parsed
/// document when the service holds none, and telling Print… that its enablement may have changed.
/// </summary>
internal interface IDocumentPermissionHost
{
    PdfDocument? PdfCoreDocument { get; }

    /// <summary>Raise CanPrint, PrintDisabledReason and PrintToolTip (#1545).</summary>
    void RaisePrintPermissionChanged();
}
