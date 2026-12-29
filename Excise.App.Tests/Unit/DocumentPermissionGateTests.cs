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
/// <see cref="DocumentPermissionGate"/> alone (#2150): with no document every
/// action is allowed silently, and turning enforcement on is raised before the content
/// properties. Refusals on a restricted document are pinned end to end by
/// <c>DocumentPermissionEnforcementTests</c>.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class DocumentPermissionGateTests
{
    private static DocumentPermissionGate Gate(ToastService toasts)
    {
        var service = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        return new DocumentPermissionGate(NullLogger.Instance, service, toasts, new OpenDocument(service, NullLogger.Instance));
    }

    [FixedAvaloniaFact]
    public void WithNoDocument_EveryActionIsAllowed_AndNoToastIsShown()
    {
        var toasts = new ToastService();
        var shown = 0;
        toasts.ToastRequested += (_, _) => shown++;
        var gate = Gate(toasts);

        gate.CurrentDocumentPermissions.Should().Be(PdfPermissions.AllAllowed);
        gate.EnsureDocumentPermission(DocumentAction.Extract, "Copying text").Should().BeTrue();
        gate.CanCopyContent.Should().BeTrue();
        gate.CopyDisabledReason.Should().BeNull();
        gate.CanAnnotateContent.Should().BeTrue();
        gate.AnnotateDisabledReason.Should().BeNull();
        shown.Should().Be(0);
    }

    [FixedAvaloniaFact]
    public void TheOverride_RaisesItself_ThenTheContentProperties_OncePerChange()
    {
        var log = new List<string>();
        var gate = Gate(new ToastService());
        gate.PropertyChanged += (_, e) => log.Add(e.PropertyName!);

        gate.EnforceDocumentRestrictions.Should().BeFalse("#2409: restrictions are not enforced by default");
        gate.IgnoreDocumentPermissions.Should().BeTrue();
        gate.EnforceDocumentRestrictions = true;
        gate.EnforceDocumentRestrictions = true;

        log.Should().Equal(
            nameof(DocumentPermissionGate.IgnoreDocumentPermissions),
            nameof(DocumentPermissionGate.EnforceDocumentRestrictions),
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
