using Excise.App.Services;
using Excise.App.ViewModels;
using Excise.Authoring.Editing;
using Excise.Redaction;
using Microsoft.Extensions.Logging.Abstractions;

namespace Excise.App.Tests.Utilities;

/// <summary><see cref="OutgoingCopyActions"/> for a class under test that is built without a window: nothing pending.</summary>
internal static class OutgoingCopyTestFactory
{
    private sealed class Host : IOutgoingCopyHost
    {
        public System.Threading.Tasks.Task FinishTypingOnPage() => System.Threading.Tasks.Task.CompletedTask;

        public void SyncPendingRedactionPages() { }

        public IEnumerable<PdfTypewriterTextOperation> TypewriterTextOperations => [];

        public RedactionOptions RedactionOptions => RedactionOptions.Default;

        public string OperationStatus { get; set; } = string.Empty;
    }

    internal static OutgoingCopyActions Create(PdfDocumentService documents, IUserDialogService dialog) =>
        new(NullLogger.Instance, documents,
            new RedactionWorkflowService(
                new RedactionService(NullLogger<RedactionService>.Instance, NullLoggerFactory.Instance),
                NullLogger<RedactionWorkflowService>.Instance),
            new RedactionWorkflowManager(), dialog, new RedactedCopyDialogFormatter(), new Host());
}
