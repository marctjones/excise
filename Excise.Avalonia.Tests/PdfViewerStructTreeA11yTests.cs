using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation.Peers;
using AwesomeAssertions;
using Excise.Avalonia.Automation;
using Excise.Avalonia.Controls;
using Excise.Core.Authoring;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Avalonia.Tests;

/// <summary>
/// Headless tests for the tagged-PDF structure layer of the accessibility
/// surface (#631): struct-tree reading order, the structure-role automation
/// peers (headings, lists, tables), and structure-based keyboard navigation.
///
/// Companion to <see cref="PdfViewerAccessibilityTests"/> (page-text and /Alt
/// peers). Runs through <see cref="HeadlessSessionGuard"/> from plain [Fact]s
/// so a headless-startup failure skips rather than crashing the host (#752),
/// and stays clear of the Avalonia.Headless.XUnit TestContext bug (#337).
/// SkiaSharp's font manager is process-wide, so this file must not parallelize
/// (the assembly's collection serialization is inherited).
/// </summary>
public class PdfViewerStructTreeA11yTests
{
    // ── harness ──────────────────────────────────────────────────────────

    private static Task<T> OnUiThread<T>(Func<T> body) =>
        HeadlessSessionGuard.Session().Dispatch(body, CancellationToken.None);

    private static (PdfViewerControl Viewer, PdfViewerAutomationPeer Peer) CreateViewerWithPeer(
        PdfDocument document)
    {
        var viewer = new PdfViewerControl { Document = document };
        var peer = (PdfViewerAutomationPeer)ControlAutomationPeer.CreatePeerForElement(viewer);
        return (viewer, peer);
    }

    private static AutomationPeer PageTextChild(AutomationPeer peer) =>
        peer.GetChildren().First(c => c.GetClassName() == "PdfPageText");

    /// <summary>The page text the line peers carry, joined (#2407).</summary>
    private static string PageText(AutomationPeer textChild) =>
        ((PdfPageTextAutomationPeer)textChild).FlatText();

    /// <summary>Every role peer in the tree, depth first: they nest in the page text (#2407).</summary>
    private static List<PdfStructRoleAutomationPeer> RolePeers(AutomationPeer peer) =>
        Descendants(peer).OfType<PdfStructRoleAutomationPeer>().ToList();

    private static IEnumerable<AutomationPeer> Descendants(AutomationPeer peer)
    {
        foreach (var child in peer.GetChildren())
        {
            yield return child;
            foreach (var d in Descendants(child))
                yield return d;
        }
    }

    private static string Normalized(string? s) =>
        string.Join(" ", (s ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // ── fixtures ─────────────────────────────────────────────────────────

    /// <summary>
    /// A raw single-page tagged PDF with two top-level struct elements of type
    /// <paramref name="structType"/>, carrying <c>/ActualText</c>
    /// <paramref name="first"/> then <paramref name="second"/> in structure
    /// order. The content stream draws the words in the OPPOSITE (geometric)
    /// order — "second" glyphs above "first" glyphs — so struct order and
    /// geometric reading order diverge, which is the only way to prove reading
    /// order really follows the structure tree.
    /// </summary>
    private static byte[] RawTaggedPdfTwoElements(string structType, string first, string second)
    {
        // Geometric top-to-bottom: the higher line reads first. Draw a marker
        // for the second element higher, the first element lower.
        const string content =
            "BT /F1 12 Tf 72 720 Td /Span <</MCID 1>> BDC (SecondGlyphs) Tj EMC " +
            "0 -24 Td /Span <</MCID 0>> BDC (FirstGlyphs) Tj EMC ET";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R /MarkInfo << /Marked true >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " +
                "/Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /StructTreeRoot /K [7 0 R 8 0 R] >>",
            $"<< /Type /StructElem /S /{structType} /ActualText ({first}) /Pg 3 0 R /K 0 >>",
            $"<< /Type /StructElem /S /{structType} /ActualText ({second}) /Pg 3 0 R /K 1 >>",
        };
        return AssembleObjects(objects);
    }

    private static byte[] AssembleObjects(string[] objects)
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

    /// <summary>
    /// A raw single-page tagged PDF whose structure elements are spelled as
    /// custom tags that <c>/RoleMap</c> resolves to standard types (ISO 32000-2
    /// §14.7.3): <c>/MyTitle</c> reaches <c>/H1</c> through a two-step chain,
    /// <c>/MySubtitle</c> maps to <c>/H2</c>, and <c>/MyPara</c> maps to
    /// <c>/P</c>. Nothing in the file is spelled <c>/H1</c> or <c>/H2</c> as an
    /// element type, so only the role map makes these headings.
    /// </summary>
    private static byte[] RawRoleMappedPdf() => AssembleObjects(new[]
    {
        "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 4 0 R /MarkInfo << /Marked true >> >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> >>",
        "<< /Type /StructTreeRoot /K [5 0 R 6 0 R 7 0 R] " +
            "/RoleMap << /MyTitle /Heading1 /Heading1 /H1 /MySubtitle /H2 /MyPara /P >> >>",
        "<< /Type /StructElem /S /MyTitle /ActualText (Mapped Title) /Pg 3 0 R >>",
        "<< /Type /StructElem /S /MyPara /ActualText (Mapped Paragraph) /Pg 3 0 R >>",
        "<< /Type /StructElem /S /MySubtitle /ActualText (Mapped Subtitle) /Pg 3 0 R >>",
    });

    /// <summary>
    /// A builder-authored tagged single page with a heading, a bullet list,
    /// and a table — real H1 / L / LI / Table / TR / TH / TD struct elements.
    /// Their body text lives in MCID marked content (not reachable read-only),
    /// so the role peers carry the ROLE with empty text — exactly the case the
    /// role mapping must still expose.
    /// </summary>
    private static PdfDocument BuilderTaggedRichDoc() =>
        PdfDocument.Open(PdfDocumentBuilder.Create()
            .Tagged()
            .Heading("Quarterly Report", 1)
            .BulletList(new[] { "First point", "Second point" })
            .Table(new[]
            {
                new[] { "Region", "Revenue" },
                new[] { "North", "100" },
            }, headerRow: true)
            .SaveToBytes());

    /// <summary>Two-page builder-tagged doc, one H1 heading per page.</summary>
    private static PdfDocument BuilderTaggedTwoPageHeadings() =>
        PdfDocument.Open(PdfDocumentBuilder.Create()
            .Tagged()
            .Heading("Page One Heading", 1)
            .Paragraph("Body of page one")
            .PageBreak()
            .Heading("Page Two Heading", 1)
            .Paragraph("Body of page two")
            .SaveToBytes());

    // ── reading order (requirement 1) ────────────────────────────────────

    [Fact]
    public async Task ReadingOrderText_FollowsStructTree_NotGeometricOrder()
    {
        await OnUiThread(() =>
        {
            var (viewer, peer) = CreateViewerWithPeer(
                PdfDocument.Open(RawTaggedPdfTwoElements("P", "First", "Second")));

            // The page-text peer now serves struct-ordered text.
            Normalized(PageText(PageTextChild(peer)))
                .Should().Be("First Second",
                    "reading order must follow the structure tree's document order");

            // Proof it is not merely the geometric text relabeled: the raw
            // glyph extraction reads the two lines top-to-bottom, the reverse.
            Normalized(viewer.Document!.GetPage(1).Text)
                .Should().Contain("SecondGlyphs").And.Contain("FirstGlyphs");
            Normalized(viewer.GetAccessibleReadingOrderText())
                .Should().NotContain("Glyphs",
                    "struct /ActualText carriers replace the geometric glyph text");
            return true;
        });
    }

    [Fact]
    public async Task ReadingOrderText_UntaggedDocument_FallsBackToGeometric()
    {
        await OnUiThread(() =>
        {
            var doc = PdfDocument.Open(PdfDocumentBuilder.Create()
                .Paragraph("Plain untagged content")
                .SaveToBytes());
            var (viewer, peer) = CreateViewerWithPeer(doc);

            // No struct tree → the geometric reading-order text is used.
            Normalized(PageText(PageTextChild(peer)))
                .Should().Contain("Plain untagged content");
            Normalized(viewer.GetAccessibleReadingOrderText())
                .Should().Be(Normalized(doc.GetPage(1).Text));
            return true;
        });
    }

    /// <summary>
    /// A one-page tagged PDF: <paramref name="content"/> drawn in 12 pt Helvetica, with one
    /// structure element per entry of <paramref name="elements"/> on it.
    /// </summary>
    private static PdfDocument TaggedPage(string content, params string[] elements)
    {
        var refs = string.Join(" ", elements.Select((_, i) => $"{7 + i} 0 R"));
        return PdfDocument.Open(AssembleObjects(new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R /MarkInfo << /Marked true >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " +
                "/Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /StructTreeRoot /K [{refs}] >>",
        }.Concat(elements.Select(e => $"<< /Type /StructElem /Pg 3 0 R {e} >>")).ToArray()));
    }

    /// <summary>The page's lines as the screen reader gets them, and any replacement read apart from them.</summary>
    private static async Task<(string[] Lines, string[] Apart)> SpokenAsync(PdfDocument document) =>
        await OnUiThread(() =>
        {
            var (viewer, peer) = CreateViewerWithPeer(document);
            return (viewer.GetAccessibleTextItems().Select(i => i.Line).ToArray(),
                peer.GetChildren().Where(c => c.GetClassName() == "PdfActualText").Select(c => c.GetName()!).ToArray());
        });

    [Fact] // #2468
    public async Task OneActualTextSpan_ReplacesItsOwnGlyphs_AndKeepsTheRestOfThePage()
    {
        var (lines, apart) = await SpokenAsync(TaggedPage(
            "BT /F1 12 Tf 72 720 Td /P <</MCID 0>> BDC (The first line stays.) Tj EMC " +
            "0 -24 Td /P <</MCID 1>> BDC (See the ) Tj EMC " +
            "/Span <</MCID 2>> BDC (of#ce ) Tj EMC /P <</MCID 3>> BDC (hours below.) Tj EMC ET",
            "/S /P /K [0 1 3]", "/S /Span /ActualText (office) /K 2"));

        lines.Should().Equal("The first line stays.", "See the office hours below.");
        apart.Should().BeEmpty("the replacement is already in its line");
    }

    [Fact] // #2468
    public async Task ActualTextInsideAWord_AddsNoSpaces()
    {
        var (lines, _) = await SpokenAsync(TaggedPage(
            "BT /F1 12 Tf 72 720 Td /P <</MCID 0>> BDC (di) Tj EMC " +
            "/Span <</MCID 1>> BDC (#) Tj EMC /P <</MCID 2>> BDC (erent) Tj EMC ET",
            "/S /P /K [0 2]", "/S /Span /ActualText (ff) /K 1"));

        lines.Should().Equal("different");
    }

    [Fact] // #2468
    public async Task AWordHyphenatedOverTwoLines_IsReadOnce_WhereItStarts()
    {
        var (lines, _) = await SpokenAsync(TaggedPage(
            "BT /F1 12 Tf 72 720 Td /P <</MCID 0>> BDC (Some ) Tj EMC " +
            "/Span <</MCID 1>> BDC (back-) Tj 0 -14 Td (ground) Tj EMC /P <</MCID 2>> BDC ( reading) Tj EMC ET",
            "/S /P /K [0 2]", "/S /Span /ActualText (background) /K 1"));

        lines.Should().Equal("Some background", "reading");
    }

    [Fact] // #2468
    public async Task ActualTextOverAWholeParagraph_IsOneItem_CoveringEveryLineItReplaces()
    {
        var items = await OnUiThread(() => CreateViewerWithPeer(TaggedPage(
            "BT /F1 12 Tf 72 720 Td /P <</MCID 0>> BDC (abc) Tj 0 -14 Td (defg) Tj EMC " +
            "0 -40 Td /P <</MCID 1>> BDC (Plain) Tj EMC ET",
            "/S /P /ActualText (Read this) /K 0", "/S /P /K 1")).Viewer.GetAccessibleTextItems());

        items.Select(i => i.Line).Should().Equal("Read this", "Plain");
        items[0].Bounds!.Value.Top.Should().BeGreaterThan(720);
        items[0].Bounds!.Value.Bottom.Should().BeLessThan(710, "the second line it replaces is part of its place");
    }

    [Fact] // #2468
    public async Task ActualTextWithNoGlyphs_IsReadBesideThePageText()
    {
        var (lines, apart) = await SpokenAsync(TaggedPage(
            "/Span <</MCID 0>> BDC 72 600 40 20 re f EMC " +
            "BT /F1 12 Tf 72 720 Td /P <</MCID 1>> BDC (Body text) Tj EMC ET",
            "/S /Span /ActualText (Drawn word) /K 0", "/S /P /K 1"));

        lines.Should().Equal("Body text");
        apart.Should().Equal("Drawn word");
    }

    [Fact] // #2468
    public async Task AnOuterActualText_ReplacesTheOneInsideIt()
    {
        var (lines, apart) = await SpokenAsync(TaggedPage(
            "BT /F1 12 Tf 72 720 Td /P <</MCID 0>> BDC (x ) Tj EMC /Span <</MCID 1>> BDC (y) Tj EMC " +
            "0 -24 Td /P <</MCID 2>> BDC (Rest) Tj EMC ET",
            "/S /P /ActualText (Outer) /K [0 << /Type /StructElem /S /Span /Pg 3 0 R /ActualText (Inner) /K 1 >>]",
            "/S /P /K 2"));

        lines.Should().Equal("Outer", "Rest");
        apart.Should().BeEmpty();
    }

    // ── role peers (requirement 2) ───────────────────────────────────────

    [Fact]
    public async Task StructRolePeers_ExposeHeadingListAndTableRoles()
    {
        await OnUiThread(() =>
        {
            var (_, peer) = CreateViewerWithPeer(BuilderTaggedRichDoc());
            var roles = RolePeers(peer);

            roles.Select(r => r.Role).Should().Contain(new[]
            {
                AccessibleStructRole.Heading,
                AccessibleStructRole.List,
                AccessibleStructRole.ListItem,
                AccessibleStructRole.Table,
                AccessibleStructRole.TableRow,
            }, "every mapped structural role on the page must be enumerable");

            // Cells appear as header or body cells.
            roles.Select(r => r.Role).Should().Contain(r =>
                r == AccessibleStructRole.TableHeaderCell || r == AccessibleStructRole.TableCell);

            // No figure duplicates the /Alt image peers.
            roles.Should().NotContain(r => r.Role == AccessibleStructRole.Figure);
            return true;
        });
    }

    [Fact]
    public async Task HeadingRolePeer_MapsToTextControlType_WithSpokenLevel()
    {
        await OnUiThread(() =>
        {
            var (_, peer) = CreateViewerWithPeer(BuilderTaggedRichDoc());

            var heading = RolePeers(peer).First(r => r.Role == AccessibleStructRole.Heading);
            heading.HeadingLevel.Should().Be(1);
            heading.GetAutomationControlType().Should().Be(AutomationControlType.Text);
            heading.GetLocalizedControlType().Should().Be("heading level 1");
            heading.IsContentElement().Should().BeTrue();
            heading.GetParent().Should().BeSameAs(PageTextChild(peer),
                "a heading stands in the page text where its line was (#2407); an orphaned peer is invisible to AT");
            return true;
        });
    }

    [Fact]
    public async Task Structure_HoldsItsLines_InsteadOfSittingBesideThem()
    {
        // #2407: the heading, list and table stand in the page text where
        // their lines were; no line repeats what a structure peer says.
        await OnUiThread(() =>
        {
            var (_, peer) = CreateViewerWithPeer(BuilderTaggedRichDoc());
            var items = PageTextChild(peer).GetChildren();

            items.OfType<PdfStructRoleAutomationPeer>().Select(r => r.Role).Should().Equal(
                new[] { AccessibleStructRole.Heading, AccessibleStructRole.List, AccessibleStructRole.Table },
                "the top-level structure, in reading order");
            items.OfType<PdfTextLineAutomationPeer>().Should().BeEmpty(
                "every line on this page belongs to the heading, the list or the table");
            peer.GetChildren().OfType<PdfStructRoleAutomationPeer>().Should().BeEmpty(
                "structure is no longer a flat sibling of the page text");
            return true;
        });
    }

    [Fact]
    public async Task ListItemsAndTableRows_NestWithTheirPositionInSet()
    {
        await OnUiThread(() =>
        {
            var (_, peer) = CreateViewerWithPeer(BuilderTaggedRichDoc());
            var items = PageTextChild(peer).GetChildren().OfType<PdfStructRoleAutomationPeer>().ToList();

            var list = items.Single(r => r.Role == AccessibleStructRole.List);
            var listItems = list.GetChildren().Cast<PdfStructRoleAutomationPeer>().ToList();
            listItems.Select(i => i.Role).Should().OnlyContain(r => r == AccessibleStructRole.ListItem);
            listItems.Select(i => (i.GetPositionInSet(), i.GetSizeOfSet())).Should().Equal((1, 2), (2, 2));
            listItems[0].GetName().Should().EndWith("First point", "a list item reads its label and body");
            listItems[1].GetName().Should().EndWith("Second point");
            listItems.Should().OnlyContain(i => ReferenceEquals(i.GetParent(), list));

            var table = items.Single(r => r.Role == AccessibleStructRole.Table);
            var rows = Descendants(table).OfType<PdfStructRoleAutomationPeer>()
                .Where(r => r.Role == AccessibleStructRole.TableRow).ToList();
            rows.Select(r => (r.GetPositionInSet(), r.GetSizeOfSet())).Should().Equal((1, 2), (2, 2));
            var lastRowCells = rows[1].GetChildren().Cast<PdfStructRoleAutomationPeer>().ToList();
            lastRowCells.Select(c => Normalized(c.GetName())).Should().Equal("North", "100");
            lastRowCells.Select(c => c.GetPositionInSet()).Should().Equal(1, 2);
            return true;
        });
    }

    [Fact]
    public async Task HeadingRolePeer_ExposesItsHeadingLevel()
    {
        await OnUiThread(() =>
        {
            var (_, peer) = CreateViewerWithPeer(BuilderTaggedRichDoc());
            RolePeers(peer).First(r => r.Role == AccessibleStructRole.Heading)
                .GetHeadingLevel().Should().Be(1);
            RolePeers(peer).First(r => r.Role == AccessibleStructRole.List)
                .GetHeadingLevel().Should().Be(0);
            return true;
        });
    }

    [Fact]
    public async Task ListAndTableRolePeers_MapToTheirControlTypes()
    {
        await OnUiThread(() =>
        {
            var (_, peer) = CreateViewerWithPeer(BuilderTaggedRichDoc());
            var roles = RolePeers(peer);

            roles.First(r => r.Role == AccessibleStructRole.List)
                .GetAutomationControlType().Should().Be(AutomationControlType.List);
            roles.First(r => r.Role == AccessibleStructRole.ListItem)
                .GetAutomationControlType().Should().Be(AutomationControlType.ListItem);
            roles.First(r => r.Role == AccessibleStructRole.Table)
                .GetAutomationControlType().Should().Be(AutomationControlType.Table);
            roles.First(r => r.Role == AccessibleStructRole.TableRow)
                .GetAutomationControlType().Should().Be(AutomationControlType.DataItem);
            return true;
        });
    }

    [Fact]
    public async Task RoleMappedCustomTags_ExposeHeadingRolePeersAtTheMappedLevel()
    {
        await OnUiThread(() =>
        {
            var doc = PdfDocument.Open(RawRoleMappedPdf());
            // The fixture spells every element as a custom tag.
            doc.GetStructureTree()!.Children.Select(c => c.Type)
                .Should().Equal("/MyTitle", "/MyPara", "/MySubtitle");

            var (_, peer) = CreateViewerWithPeer(doc);
            var roles = RolePeers(peer);

            roles.Select(r => (r.Role, r.HeadingLevel)).Should().Equal(
                new[] { (AccessibleStructRole.Heading, 1), (AccessibleStructRole.Heading, 2) },
                "/RoleMap resolves the custom tags to /H1 and /H2; /MyPara maps to /P, which has no role peer");
            roles.Select(r => Normalized(r.GetName())).Should().Equal("Mapped Title", "Mapped Subtitle");
            roles[0].GetLocalizedControlType().Should().Be("heading level 1");
            roles[1].GetLocalizedControlType().Should().Be("heading level 2");
            return true;
        });
    }

    [Fact]
    public async Task NextHeading_ReachesHeadingsSpelledAsRoleMappedCustomTags()
    {
        await OnUiThread(() =>
        {
            var (viewer, _) = CreateViewerWithPeer(PdfDocument.Open(RawRoleMappedPdf()));

            viewer.MoveToNextStructure(backward: false, headingsOnly: true).Should().BeTrue();
            var first = viewer.CurrentStructureNavigationTarget!.Value;
            (first.Role, first.HeadingLevel, first.Text)
                .Should().Be((AccessibleStructRole.Heading, 1, "Mapped Title"));

            viewer.MoveToNextStructure(backward: false, headingsOnly: true).Should().BeTrue();
            var second = viewer.CurrentStructureNavigationTarget!.Value;
            (second.Role, second.HeadingLevel, second.Text)
                .Should().Be((AccessibleStructRole.Heading, 2, "Mapped Subtitle"));

            viewer.MoveToNextStructure(backward: false, headingsOnly: true)
                .Should().BeFalse("the mapped paragraph is not a heading");
            return true;
        });
    }

    [Fact]
    public async Task HeadingRolePeer_ExposesRealBodyText_ViaMcid()
    {
        // #776: the heading in BuilderTaggedRichDoc carries NO /ActualText — its
        // text lives only in MCID marked content. Before the MCID→letter bridge
        // its role peer read as role-only (empty name); now it must expose the
        // real glyphs "Quarterly Report".
        await OnUiThread(() =>
        {
            var (_, peer) = CreateViewerWithPeer(BuilderTaggedRichDoc());

            var heading = RolePeers(peer).First(r => r.Role == AccessibleStructRole.Heading);
            Normalized(heading.GetName())
                .Should().Be("Quarterly Report",
                    "a screen reader must read the heading's real body text, not just its role");
            return true;
        });
    }

    [Fact]
    public async Task UntaggedDocument_HasNoStructRolePeers()
    {
        await OnUiThread(() =>
        {
            var doc = PdfDocument.Open(PdfDocumentBuilder.Create()
                .Paragraph("No structure here")
                .SaveToBytes());
            var (_, peer) = CreateViewerWithPeer(doc);
            RolePeers(peer).Should().BeEmpty();
            return true;
        });
    }

    // ── keyboard navigation (requirement 3) ──────────────────────────────

    [Fact]
    public async Task NextHeading_LandsOnHeadingsInDocumentOrder()
    {
        await OnUiThread(() =>
        {
            var (viewer, _) = CreateViewerWithPeer(
                PdfDocument.Open(RawTaggedPdfTwoElements("H1", "Alpha Heading", "Beta Heading")));

            viewer.CurrentStructureNavigationTarget.Should().BeNull("no navigation yet");

            viewer.MoveToNextStructure(backward: false, headingsOnly: true).Should().BeTrue();
            var first = viewer.CurrentStructureNavigationTarget;
            first.Should().NotBeNull();
            first!.Value.Role.Should().Be(AccessibleStructRole.Heading);
            first.Value.Text.Should().Be("Alpha Heading");

            viewer.MoveToNextStructure(backward: false, headingsOnly: true).Should().BeTrue();
            viewer.CurrentStructureNavigationTarget!.Value.Text.Should().Be("Beta Heading");

            viewer.MoveToNextStructure(backward: false, headingsOnly: true)
                .Should().BeFalse("there is no heading after the last one");

            // Backward returns to the first heading.
            viewer.MoveToNextStructure(backward: true, headingsOnly: true).Should().BeTrue();
            viewer.CurrentStructureNavigationTarget!.Value.Text.Should().Be("Alpha Heading");
            return true;
        });
    }

    [Fact]
    public async Task NextHeading_CrossesPageBoundary_AndMovesCurrentPage()
    {
        await OnUiThread(() =>
        {
            var (viewer, _) = CreateViewerWithPeer(BuilderTaggedTwoPageHeadings());
            viewer.CurrentPage.Should().Be(1);

            // First heading is on page 1.
            viewer.MoveToNextStructure(backward: false, headingsOnly: true).Should().BeTrue();
            viewer.CurrentStructureNavigationTarget!.Value.Page.Should().Be(1);
            viewer.CurrentPage.Should().Be(1);

            // Next heading lives on page 2 — navigation must bring it on screen.
            viewer.MoveToNextStructure(backward: false, headingsOnly: true).Should().BeTrue();
            viewer.CurrentStructureNavigationTarget!.Value.Page.Should().Be(2);
            viewer.CurrentPage.Should().Be(2, "landing on a heading must show its page");
            return true;
        });
    }

    [Fact]
    public async Task StructureNavigation_UntaggedDocument_IsNoOp()
    {
        await OnUiThread(() =>
        {
            var doc = PdfDocument.Open(PdfDocumentBuilder.Create()
                .Paragraph("Nothing to navigate")
                .SaveToBytes());
            var (viewer, _) = CreateViewerWithPeer(doc);

            viewer.MoveToNextStructure(backward: false, headingsOnly: true).Should().BeFalse();
            viewer.CurrentStructureNavigationTarget.Should().BeNull();
            return true;
        });
    }
}
