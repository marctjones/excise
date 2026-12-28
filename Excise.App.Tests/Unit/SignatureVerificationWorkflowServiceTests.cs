using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.Core.Signatures;
using Xunit;

namespace Excise.App.Tests.Unit;

public class SignatureVerificationWorkflowServiceTests
{
    private static readonly SignatureVerificationWorkflowService Workflow =
        new(new SignatureVerificationService(null), new SignatureVerificationSummaryFormatter());

    [Fact]
    public async Task CheckAsync_OnAFileItCannotRead_ReportsThatItCouldNotCheck()
    {
        var report = await Workflow.CheckAsync("/definitely/not/a/document.pdf", null, null, TestContext.Current.CancellationToken);

        report.Severity.Should().Be(NoticeSeverity.Warning);
        report.Title.Should().Be("Signature could not be checked");
        var details = Workflow.TechnicalDetails(report.Signatures.Should().ContainSingle().Subject);
        details.Should().Contain("Signature: unknown").And.Contain("CMS signature check: failed")
            .And.Contain("Certificate trust chain: not evaluated");
    }

    [Fact]
    public async Task CheckAsync_Cancelled_GivesNoResult()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var check = () => Workflow.CheckAsync("/definitely/not/a/document.pdf", null, null, cancelled.Token);

        await check.Should().ThrowAsync<OperationCanceledException>();
    }
}
