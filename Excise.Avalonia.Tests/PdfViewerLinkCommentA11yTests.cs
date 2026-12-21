using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using AwesomeAssertions;
using Excise.Avalonia.Automation;
using Excise.Avalonia.Controls;
using Excise.Core.Authoring;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Xunit;

namespace Excise.Avalonia.Tests;

/// <summary>
/// Headless tests for the links and comments the viewer's automation tree
/// exposes (#2406), the page text split into line peers (#2407) and the
/// selection live region (#2407).
/// </summary>
public class PdfViewerLinkCommentA11yTests
{
    private static Task<T> OnUiThread<T>(Func<T> body) =>
        HeadlessSessionGuard.Session().Dispatch(body, CancellationToken.None);

    private static (PdfViewerControl Viewer, PdfViewerAutomationPeer Peer) CreateViewerWithPeer(
        PdfDocument document)
    {
        var viewer = new PdfViewerControl { Document = document };
        var peer = (PdfViewerAutomationPeer)ControlAutomationPeer.CreatePeerForElement(viewer);
        return (viewer, peer);
    }

    private static List<AutomationPeer> ChildrenOfClass(AutomationPeer peer, string className) =>
        peer.GetChildren().Where(c => c.GetClassName() == className).ToList();

    /// <summary>
    /// Two pages, written byte for byte. Page 1 carries:
    /// a URI link with no /Contents over the text "Visit example site";
    /// an internal link to page 2 with /Contents "Jump to appendix";
    /// a link with neither, whose only label is its tagged /Link element's
    /// marked content ("Tagged label", drawn away from the link so the
    /// text-under-rect fallback cannot be what names it);
    /// a sticky note by "Dana Reviewer"; and a hidden highlight with
    /// /Contents, which must not be announced.
    /// </summary>
    internal static byte[] LinksAndCommentsPdf()
    {
        const string page1 =
            "BT /F1 12 Tf 72 720 Td (Visit example site) Tj ET\n" +
            "BT /F1 12 Tf 72 690 Td (See page two) Tj ET\n" +
            "/Link << /MCID 0 >> BDC BT /F1 12 Tf 72 300 Td (Tagged label) Tj ET EMC";
        const string page2 = "BT /F1 12 Tf 72 720 Td (Appendix) Tj ET";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 12 0 R /MarkInfo << /Marked true >> >>",
            "<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> " +
                "/Contents 5 0 R /Annots [8 0 R 9 0 R 10 0 R 11 0 R 14 0 R] /StructParents 0 >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {page1.Length} >>\nstream\n{page1}\nendstream",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 7 0 R >>",
            $"<< /Length {page2.Length} >>\nstream\n{page2}\nendstream",
            "<< /Type /Annot /Subtype /Link /Rect [70 715 250 735] /A << /S /URI /URI (https://example.com/) >> >>",
            "<< /Type /Annot /Subtype /Link /Rect [70 685 250 705] /Contents (Jump to appendix) /Dest [6 0 R /Fit] >>",
            "<< /Type /Annot /Subtype /Link /Rect [400 100 450 120] /A << /S /URI /URI (https://example.org/) >> /StructParent 1 >>",
            "<< /Type /Annot /Subtype /Text /Rect [500 700 520 720] /T (Dana Reviewer) /Contents (Please check this figure) >>",
            "<< /Type /StructTreeRoot /K 13 0 R >>",
            "<< /Type /StructElem /S /Link /P 12 0 R /Pg 3 0 R /K [0 << /Type /OBJR /Obj 10 0 R >>] >>",
            "<< /Type /Annot /Subtype /Highlight /F 2 /Rect [70 400 200 420] /Contents (Hidden remark) >>",
        };
        return RawPdf(objects);
    }

    internal static byte[] RawPdf(string[] objects)
    {
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new long[objects.Length + 1];
        for (int i = 0; i < objects.Length; i++)
        {
            offsets[i + 1] = sb.Length; // ASCII-only, so char count == byte offset
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        long xref = sb.Length;
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        for (int i = 1; i <= objects.Length; i++)
            sb.Append($"{offsets[i]:0000000000} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    // ── links (#2406) ────────────────────────────────────────────────────

    /// <summary>
    /// A two-column table of contents whose links cover only the page numbers,
    /// as the IRS 1040 instructions' do: "What's New . . . 6" on the left and
    /// "Index . . . 9" on the right, on one line.
    /// </summary>
    private static byte[] ContentsPagePdf()
    {
        const string content =
            "BT /F1 12 Tf 72 700 Td (What's New) Tj ET\n" +
            "BT /F1 12 Tf 140 700 Td (. . . . . . . . . . . . . . . . . . . . . .) Tj ET\n" +
            "BT /F1 12 Tf 300 700 Td (6) Tj ET\n" +
            "BT /F1 12 Tf 350 700 Td (Index) Tj ET\n" +
            "BT /F1 12 Tf 385 700 Td (. . . . . . . . . . . . . . . . . . . . . . . . .) Tj ET\n" +
            "BT /F1 12 Tf 560 700 Td (9) Tj ET";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> " +
                "/Contents 5 0 R /Annots [6 0 R 7 0 R] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Annot /Subtype /Link /Rect [298 697 310 712] /Dest [3 0 R /Fit] >>",
            "<< /Type /Annot /Subtype /Link /Rect [558 697 570 712] /Dest [3 0 R /Fit] >>",
        };
        return RawPdf(objects);
    }

    [Fact]
    public async Task ContentsLink_OverOnlyItsPageNumber_IsNamedForItsEntry()
    {
        await OnUiThread(() =>
        {
            var (_, peer) = CreateViewerWithPeer(PdfDocument.Open(ContentsPagePdf()));

            // Helvetica's standard encoding reads the ' byte as a right single quote.
            ChildrenOfClass(peer, "PdfLink").Select(l => l.GetName()).Should().Equal(
                new[] { "What\u2019s New, page 6", "Index, page 9" },
                "#2477: a link over just \"6\" reads as its contents entry, and each column's entry stays its own");
            return true;
        });
    }

    [Fact]
    public async Task Links_AreHyperlinkPeers_InReadingOrder_NamedForWhatTheySay()
    {
        await OnUiThread(() =>
        {
            var (_, peer) = CreateViewerWithPeer(PdfDocument.Open(LinksAndCommentsPdf()));

            var links = ChildrenOfClass(peer, "PdfLink");
            links.Select(l => l.GetName()).Should().Equal(
                new[] { "Visit example site", "Jump to appendix", "Tagged label" },
                "text under the link, then /Contents, then the tagged /Link text name each link, top to bottom");
            links.Should().OnlyContain(l => l.GetAutomationControlType() == AutomationControlType.Hyperlink);
            links.Select(l => l.GetHelpText()).Should().Equal(
                "https://example.com/", "Go to page 2", "https://example.org/");
            links.Should().OnlyContain(l => l.IsControlElement() && l.IsContentElement());
            links.Should().OnlyContain(l => ReferenceEquals(l.GetParent(), peer));
            return true;
        });
    }

    [Fact]
    public async Task InvokingAnInternalLink_FollowsItThroughTheClickPath()
    {
        await OnUiThread(() =>
        {
            var (viewer, peer) = CreateViewerWithPeer(PdfDocument.Open(LinksAndCommentsPdf()));
            // The host navigates on LinkClicked, as PageNavigationViewModel does.
            viewer.LinkClicked += (_, e) => viewer.CurrentPage = e.PageNumber;

            var internalLink = ChildrenOfClass(peer, "PdfLink").Single(l => l.GetName() == "Jump to appendix");
            internalLink.GetProvider<IInvokeProvider>().Should().NotBeNull();
            internalLink.GetProvider<IInvokeProvider>()!.Invoke();

            viewer.CurrentPage.Should().Be(2, "Invoke must follow the link the way a click does");
            peer.NotifyPageTextChanged();
            ChildrenOfClass(peer, "PdfLink").Should().BeEmpty("page 2 has no links");
            return true;
        });
    }

    [Fact]
    public async Task InvokingAUriLink_RaisesTheExternalLinkEvent_NotANavigation()
    {
        await OnUiThread(() =>
        {
            var (viewer, peer) = CreateViewerWithPeer(PdfDocument.Open(LinksAndCommentsPdf()));
            string? opened = null;
            viewer.ExternalLinkClicked += (_, e) => opened = e.Uri;

            ChildrenOfClass(peer, "PdfLink")[0].GetProvider<IInvokeProvider>()!.Invoke();

            opened.Should().Be("https://example.com/",
                "external links go through the host's confirmation, as a click does (#625)");
            viewer.CurrentPage.Should().Be(1);
            return true;
        });
    }

    // ── comments (#2406) ─────────────────────────────────────────────────

    [Fact]
    public async Task Comments_AreAnnouncedWithAuthor_HiddenOnesAreNot()
    {
        await OnUiThread(() =>
        {
            var (_, peer) = CreateViewerWithPeer(PdfDocument.Open(LinksAndCommentsPdf()));

            var comments = ChildrenOfClass(peer, "PdfComment");
            comments.Select(c => c.GetName()).Should().Equal(
                new[] { "Comment by Dana Reviewer: Please check this figure" },
                "a hidden highlight is not on screen, so it is not announced");
            comments[0].GetLocalizedControlType().Should().Be("comment");
            comments[0].GetHelpText().Should().Be("Note");
            return true;
        });
    }

    [Fact]
    public async Task Comments_FollowTheShowCommentsToggle()
    {
        await OnUiThread(() =>
        {
            var (viewer, peer) = CreateViewerWithPeer(PdfDocument.Open(LinksAndCommentsPdf()));
            ChildrenOfClass(peer, "PdfComment").Should().HaveCount(1);

            viewer.ShowCommentAnnotations = false;
            peer.NotifyPageTextChanged();

            ChildrenOfClass(peer, "PdfComment").Should().BeEmpty(
                "a screen reader hears what a sighted user sees");
            ChildrenOfClass(peer, "PdfLink").Should().HaveCount(3, "links are not comments");
            return true;
        });
    }

    [Fact]
    public async Task ChildOrder_IsPageText_Links_Comments_ThenSelection()
    {
        await OnUiThread(() =>
        {
            var (_, peer) = CreateViewerWithPeer(PdfDocument.Open(LinksAndCommentsPdf()));
            var classes = peer.GetChildren().Select(c => c.GetClassName()).ToList();

            classes[0].Should().Be("PdfPageText");
            classes.LastIndexOf("PdfLink").Should().BeLessThan(classes.IndexOf("PdfComment"));
            classes.IndexOf("PdfComment").Should().BeLessThan(classes.IndexOf("PdfSelection"));
            return true;
        });
    }

    // ── page text lines (#2407) ──────────────────────────────────────────

    [Fact]
    public async Task PageText_IsOneTextPeerPerLine_InReadingOrder()
    {
        await OnUiThread(() =>
        {
            using var builder = PdfDocument.CreateNew();
            var page = builder.Pages.AddBlank();
            using (var g = page.GetGraphics())
            {
                g.DrawString("Second line here", PdfFont.Helvetica(12), PdfBrush.Black, 100, 650);
                g.DrawString("First line here", PdfFont.Helvetica(12), PdfBrush.Black, 100, 700);
                g.Flush();
            }
            var (_, peer) = CreateViewerWithPeer(PdfDocument.Open(builder.SaveToBytes()));

            var text = peer.GetChildren().First(c => c.GetClassName() == "PdfPageText");
            text.GetName().Should().Be("Page 1");
            var lines = text.GetChildren();
            lines.Select(l => l.GetName()).Should().Equal("First line here", "Second line here");
            lines.Should().OnlyContain(l =>
                l.GetAutomationControlType() == AutomationControlType.Text
                && l.GetClassName() == "PdfTextLine"
                && ReferenceEquals(l.GetParent(), text));
            return true;
        });
    }

    [Fact]
    public async Task PageText_LinePeersAreStable_UntilThePageChanges()
    {
        await OnUiThread(() =>
        {
            var (viewer, peer) = CreateViewerWithPeer(PdfDocument.Open(PdfDocumentBuilder.Create()
                .Paragraph("Alpha page one")
                .PageBreak()
                .Paragraph("Beta page two")
                .SaveToBytes()));
            var text = peer.GetChildren().First(c => c.GetClassName() == "PdfPageText");
            var first = text.GetChildren()[0];

            text.GetChildren()[0].Should().BeSameAs(first,
                "assistive technology keeps element identity across unrelated refreshes");

            bool childrenChanged = false;
            text.ChildrenChanged += (_, _) => childrenChanged = true;
            viewer.CurrentPage = 2;
            peer.NotifyPageTextChanged();

            childrenChanged.Should().BeTrue();
            text.GetName().Should().Be("Page 2");
            text.GetChildren().Select(l => l.GetName()).Should().Equal("Beta page two");
            return true;
        });
    }

    // ── selection live region (#2407) ────────────────────────────────────

    [Fact]
    public async Task Selection_IsAPoliteLiveRegion_NamedForTheSelectedText()
    {
        await OnUiThread(() =>
        {
            var (viewer, peer) = CreateViewerWithPeer(PdfDocument.Open(LinksAndCommentsPdf()));
            var selection = ChildrenOfClass(peer, "PdfSelection").Single();
            selection.GetLiveSetting().Should().Be(global::Avalonia.Automation.AutomationLiveSetting.Polite);
            (selection.GetName() ?? string.Empty).Should().BeEmpty("nothing is selected yet");

            viewer.SelectAllText().Should().BeTrue();

            selection.GetName().Should().StartWith("Selected: Visit example site");
            return true;
        });
    }
}
