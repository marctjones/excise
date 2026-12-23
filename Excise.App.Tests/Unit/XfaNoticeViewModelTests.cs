using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.App.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// <see cref="XfaNoticeViewModel"/> against a fake host (#2150): the banner classifies the
/// host's document, not one it finds elsewhere, and clearing it resets every flag. The banner
/// through the main view-model and the window is <c>XfaFormNoticeTests</c>.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class XfaNoticeViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"xfa-notice-{Guid.NewGuid():N}");
    private readonly List<PdfDocument> _open = new();

    public XfaNoticeViewModelTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var doc in _open) doc.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private sealed class FakeHost : IXfaNoticeHost
    {
        public PdfDocument? PdfCoreDocument { get; set; }
    }

    private PdfDocument DynamicXfaDocument()
    {
        var basePath = Path.Combine(_dir, "base.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(basePath, "Please wait...");
        var path = Path.Combine(_dir, "dynamic.pdf");
        using (var doc = PdfDocument.Open(basePath))
        {
            doc.Catalog["NeedsRendering"] = PdfBoolean.True;
            if (doc.Resolve(doc.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance) is not PdfDictionary acroForm)
            {
                acroForm = new PdfDictionary { ["Fields"] = new PdfArray() };
                doc.Catalog["AcroForm"] = doc.AddIndirectObject(acroForm);
            }
            acroForm["XFA"] = doc.AddIndirectObject(new PdfStream(Encoding.UTF8.GetBytes(
                "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\"><template/></xdp:xdp>")));
            doc.Save(path);
        }
        var opened = PdfDocument.Open(path);
        _open.Add(opened);
        return opened;
    }

    private static XfaNoticeViewModel Create(FakeHost host, ToastService? toasts = null) =>
        new(NullLogger.Instance, new PdfDocumentService(NullLogger<PdfDocumentService>.Instance),
            toasts ?? new ToastService(), host);

    [FixedAvaloniaFact]
    public void Refresh_WithNoDocument_KeepsTheBannerClosed()
    {
        var notice = Create(new FakeHost());

        notice.RefreshXfaNotice();

        notice.XfaFormKind.Should().Be(PdfXfaFormKind.None);
        notice.IsXfaNoticeOpen.Should().BeFalse();
        notice.XfaNoticeTitle.Should().BeEmpty();
        notice.XfaNoticeMessage.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public void Refresh_ClassifiesTheHostsDocument_AndWarnsWhenNoLayoutWasMade()
    {
        var host = new FakeHost { PdfCoreDocument = DynamicXfaDocument() };
        var notice = Create(host);
        var raised = new List<string?>();
        notice.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        notice.RefreshXfaNotice();

        notice.XfaFormKind.Should().Be(PdfXfaFormKind.Dynamic);
        notice.IsXfaFormLaidOut.Should().BeFalse("the document service laid nothing out");
        notice.IsXfaNoticeOpen.Should().BeTrue();
        notice.XfaNoticeSeverity.Should().Be(NoticeSeverity.Warning);
        notice.XfaNoticeTitle.Should().Be(XfaNoticeViewModel.DynamicXfaNoticeTitle);
        notice.XfaNoticeMessage.Should().Be(XfaNoticeViewModel.DynamicXfaNoticeMessage);
        raised.Should().Contain(new[]
        {
            nameof(XfaNoticeViewModel.XfaFormKind), nameof(XfaNoticeViewModel.XfaNoticeTitle),
            nameof(XfaNoticeViewModel.XfaNoticeMessage), nameof(XfaNoticeViewModel.XfaNoticeSeverity),
            nameof(XfaNoticeViewModel.IsXfaNoticeOpen),
        }, "the main view-model relays these names to the banner's bindings");
    }

    /// <summary>#2630: a slow form is not one Excise "can't display yet".</summary>
    [FixedAvaloniaFact]
    public void Refresh_WhenTheLayoutRanOutOfTime_SaysThat()
    {
        var host = new FakeHost { PdfCoreDocument = DynamicXfaDocument() };
        var notice = new XfaNoticeViewModel(NullLogger.Instance,
            new PdfDocumentService(NullLogger<PdfDocumentService>.Instance)
            {
                XfaLayout = new Excise.Core.Xfa.XfaLayoutResult { Status = Excise.Core.Xfa.XfaLayoutStatus.Failed, TimedOut = true },
            },
            new ToastService(), host);

        notice.RefreshXfaNotice();

        notice.XfaNoticeMessage.Should().Be(XfaNoticeViewModel.TooSlowXfaNoticeMessage);
    }

    [FixedAvaloniaFact]
    public void Refresh_WhenDetectionFails_SaysSo_InsteadOfShowingNothing()
    {
        // #2385: a failed detection used to read as "not an XFA form", so a dynamic form
        // opened on its "Please wait" page with no explanation.
        var document = DynamicXfaDocument();
        document.Dispose();
        var toasts = new ToastService();
        var titles = new List<string>();
        toasts.ToastRequested += (_, e) => titles.Add(e.Message);
        var notice = Create(new FakeHost { PdfCoreDocument = document }, toasts);

        notice.RefreshXfaNotice();

        titles.Should().Equal(XfaNoticeViewModel.XfaDetectionFailedToastTitle);
        notice.IsXfaNoticeOpen.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public void Clear_ResetsEveryFlag()
    {
        var notice = Create(new FakeHost { PdfCoreDocument = DynamicXfaDocument() });
        notice.RefreshXfaNotice();

        notice.ClearXfaNotice();

        notice.XfaFormKind.Should().Be(PdfXfaFormKind.None);
        notice.IsXfaFormLaidOut.Should().BeFalse();
        notice.HasXfaLayoutWarnings.Should().BeFalse();
        notice.IsXfaNoticeOpen.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public void ReportCertificationRemovals_WithNothingRemoved_ShowsNoToast()
    {
        var toasts = new ToastService();
        var shown = 0;
        toasts.ToastRequested += (_, _) => shown++;
        var notice = Create(new FakeHost(), toasts);

        notice.ReportCertificationRemovals(null);
        notice.ReportCertificationRemovals(Array.Empty<string>());

        shown.Should().Be(0);
    }
}
