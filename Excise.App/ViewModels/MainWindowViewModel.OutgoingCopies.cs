using System.Collections.Generic;
using Excise.Core.Editing;
using Excise.Core.Redaction;

namespace Excise.App.ViewModels;

/// <summary>What <see cref="OutgoingCopyActions"/> reads from the window (#2561).</summary>
internal partial class MainWindowViewModel : IOutgoingCopyHost
{
    /// <summary>Marked areas and typed text in the new files other commands write.</summary>
    internal OutgoingCopyActions OutgoingCopies { get; private set; }

    Task IOutgoingCopyHost.FinishTypingOnPage() => FinishTypingOnPage();

    void IOutgoingCopyHost.SyncPendingRedactionPages() => SyncPendingRedactionPages();

    IEnumerable<PdfTypewriterTextOperation> IOutgoingCopyHost.TypewriterTextOperations => TypewriterTextOperations;

    RedactionOptions IOutgoingCopyHost.RedactionOptions => RedactionPreferences.ToOptions();
}
