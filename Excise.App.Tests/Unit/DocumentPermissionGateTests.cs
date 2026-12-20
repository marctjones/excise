using System.Collections.Generic;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// <see cref="DocumentPermissionGate"/> against a fake host (#2150): with no document every
/// action is allowed silently, and turning enforcement on tells Print… before the content
/// properties change. Refusals on a restricted document are pinned end to end by
/// <c>DocumentPermissionEnforcementTests</c>.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class DocumentPermissionGateTests
{
    private sealed class FakeHost(List<string> log) : IDocumentPermissionHost
    {
        public PdfDocument? PdfCoreDocument => null;

        public void RaisePrintPermissionChanged() => log.Add("print");
    }

    [FixedAvaloniaFact]
    public void WithNoDocument_EveryActionIsAllowed_AndNoToastIsShown()
    {
        var toasts = new ToastService();
        var shown = 0;
        toasts.ToastRequested += (_, _) => shown++;
        var gate = new DocumentPermissionGate(NullLogger.Instance,
            new PdfDocumentService(NullLogger<PdfDocumentService>.Instance), toasts, new FakeHost(new List<string>()));

        gate.CurrentDocumentPermissions.Should().Be(PdfPermissions.AllAllowed);
        gate.EnsureDocumentPermission(DocumentAction.Extract, "Copying text").Should().BeTrue();
        gate.CanCopyContent.Should().BeTrue();
        gate.CopyDisabledReason.Should().BeNull();
        gate.CanAnnotateContent.Should().BeTrue();
        gate.AnnotateDisabledReason.Should().BeNull();
        shown.Should().Be(0);
    }

    [FixedAvaloniaFact]
    public void TheOverride_RaisesItself_ThenPrint_ThenTheContentProperties_OncePerChange()
    {
        var log = new List<string>();
        var gate = new DocumentPermissionGate(NullLogger.Instance,
            new PdfDocumentService(NullLogger<PdfDocumentService>.Instance), new ToastService(), new FakeHost(log));
        gate.PropertyChanged += (_, e) => log.Add(e.PropertyName!);

        gate.EnforceDocumentRestrictions.Should().BeFalse("#2409: restrictions are not enforced by default");
        gate.IgnoreDocumentPermissions.Should().BeTrue();
        gate.EnforceDocumentRestrictions = true;
        gate.EnforceDocumentRestrictions = true;

        log.Should().Equal(
            nameof(DocumentPermissionGate.IgnoreDocumentPermissions),
            nameof(DocumentPermissionGate.EnforceDocumentRestrictions),
            "print",
            nameof(DocumentPermissionGate.CanCopyContent),
            nameof(DocumentPermissionGate.CopyDisabledReason),
            nameof(DocumentPermissionGate.CanAnnotateContent),
            nameof(DocumentPermissionGate.AnnotateDisabledReason),
            nameof(DocumentPermissionGate.DocumentRestrictionList),
            nameof(DocumentPermissionGate.HasDocumentRestrictions),
            nameof(DocumentPermissionGate.DocumentRestrictionsLabel),
            nameof(DocumentPermissionGate.DocumentRestrictionsToolTip),
            nameof(DocumentPermissionGate.CanRemoveRestrictions));
    }
}
