using Excise.Core.Document;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="XfaNoticeViewModel"/> needs from the window's view-model: the open document
/// it classifies.
/// </summary>
internal interface IXfaNoticeHost
{
    PdfDocument? PdfCoreDocument { get; }
}
