using Avalonia;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The current page's content as the automation tree announces it: page text
/// line by line with the tagged structure (headings, lists, tables) spliced in
/// where its text sits (#2407), and the page's links and comments (#2406).
///
/// <para>
/// Read-only over what the viewer already loads: the reading-ordered letters
/// text selection uses, the per-page link and annotation caches hit-testing
/// uses, and the one structure model. Nothing here is computed until an
/// automation client asks.
/// </para>
/// </summary>
public partial class PdfViewerControl
{
    /// <summary>
    /// The current page's links in reading order, each with the name a
    /// screen reader announces (#2406). Empty when no document is loaded.
    /// </summary>
    internal IReadOnlyList<AccessibleLink> GetAccessibleLinks() => _accessibility.GetAccessibleLinks();


    /// <summary>
    /// The current page's comments (markup annotations with <c>/Contents</c>)
    /// in reading order (#2406). Empty while comments are hidden, so a screen
    /// reader hears what a sighted user sees.
    /// </summary>
    internal IReadOnlyList<AccessibleComment> GetAccessibleComments() => _accessibility.GetAccessibleComments();


    /// <summary>
    /// Follow a link exactly as a click on it does: the same three events,
    /// so the host's link policy (#625: external links ask, dangerous ones
    /// are refused) is never forked.
    /// </summary>
    internal void ActivateLink(PdfLink link)
    {
        switch (link.Kind)
        {
            case PdfLinkKind.InternalDestination:
                LinkClicked?.Invoke(this, new LinkClickedEventArgs(link.DestinationPage));
                break;
            case PdfLinkKind.ExternalUri:
                ExternalLinkClicked?.Invoke(this, new ExternalLinkClickedEventArgs(link.Uri!));
                break;
            case PdfLinkKind.Dangerous:
                DangerousLinkClicked?.Invoke(this, new DangerousLinkClickedEventArgs(link.DangerousActionType!));
                break;
        }
    }

    /// <summary>
    /// The current page's text as a sequence of lines and structure elements
    /// in reading order (#2407). On an untagged page every item is a line. On
    /// a tagged page a heading, list or table replaces the lines its text
    /// covers, so it holds its text instead of sitting beside it; structure
    /// whose text is not found on any line follows the lines.
    /// </summary>
    internal IReadOnlyList<AccessibleTextItem> GetAccessibleTextItems() => _accessibility.GetAccessibleTextItems();


    /// <summary>
    /// Where a rectangle of the current page is on screen, in the coordinates
    /// of this control's visual root (what
    /// <see cref="global::Avalonia.Automation.Peers.AutomationPeer.GetBoundingRectangle"/>
    /// reports), or the whole page when <paramref name="contentRect"/> is null
    /// (#2477). Computed on each call, so it follows scrolling and zoom. Null
    /// when there is no page, the viewer is not in a visual tree, or the page
    /// is not laid out (a continuous-view page outside the realized window).
    /// </summary>
    internal Rect? GetAccessibleClientBounds(PdfRectangle? contentRect) => _accessibility.GetAccessibleClientBounds(contentRect);


    /// <summary>
    /// Whether <paramref name="clientRect"/> (from
    /// <see cref="GetAccessibleClientBounds"/>) lies wholly outside the part of
    /// the viewer that is showing (#2477): scrolled out of view.
    /// </summary>
    internal bool IsAccessibleRectOffscreen(Rect clientRect) => _accessibility.IsAccessibleRectOffscreen(clientRect);


    /// <summary>
    /// The structure nodes on the current page whose nearest enclosing node is
    /// <paramref name="parentId"/>, in document order (#2407).
    /// </summary>
    internal IReadOnlyList<AccessibleStructNode> GetAccessibleStructChildren(int parentId) => _accessibility.GetAccessibleStructChildren(parentId);
}

/// <summary>A link on the current page as the automation tree exposes it (#2406).</summary>
/// <param name="Name">What the link says: its <c>/Contents</c>, its tagged text, or the text under it.</param>
/// <param name="Target">Where it goes, for the help text.</param>
/// <param name="Link">The link a click would follow.</param>
internal readonly record struct AccessibleLink(string Name, string Target, PdfLink Link);

/// <summary>A comment on the current page as the automation tree exposes it (#2406).</summary>
/// <param name="Name">"Comment by {author}: {text}", or "Comment: {text}" without an author.</param>
/// <param name="Subtype">The annotation kind (note, highlight, …).</param>
/// <param name="Rect">Where it is on the page, content-stream points (#2477).</param>
internal readonly record struct AccessibleComment(string Name, PdfAnnotationSubtype Subtype, PdfRectangle Rect);

/// <summary>
/// One item of the page text (#2407): a line, or a structure element that
/// holds the lines its text covers.
/// </summary>
/// <param name="Line">The line's text, or empty for a structure element.</param>
/// <param name="Node">The structure element, or null for a line.</param>
/// <param name="Bounds">Where it is on the page, content-stream points, or null when
/// that is not known (#2477).</param>
internal readonly record struct AccessibleTextItem(string Line, AccessibleStructNode? Node, PdfRectangle? Bounds);
