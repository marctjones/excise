using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Excise.Core.Document;
using Excise.Core.Localization;
using Excise.Objects.Localization;
using Excise.Objects.Primitives;

namespace Excise.Avalonia.Controls;

/// <summary>Link hit-testing and hover on the viewer (#625, #667).</summary>
internal sealed class ViewerLinkPointer
{
    private readonly PdfViewerControl _viewer;
    private readonly ViewerPointerMapping _mapping;
    internal ViewerLinkPointer(PdfViewerControl viewer, ViewerPointerMapping mapping)
    {
        _viewer = viewer;
        _mapping = mapping;
    }

    internal void ActivateLink(PdfLink link)
    {
        switch (link.Kind)
        {
            case PdfLinkKind.InternalDestination:
                _viewer.RaiseLinkClicked(new LinkClickedEventArgs(link.DestinationPage)
                {
                    Left = link.DestinationLeft,
                    Top = link.DestinationTop,
                });
                break;
            case PdfLinkKind.ExternalUri:
                _viewer.RaiseExternalLinkClicked(new ExternalLinkClickedEventArgs(link.Uri!));
                break;
            case PdfLinkKind.Dangerous:
                _viewer.RaiseDangerousLinkClicked(new DangerousLinkClickedEventArgs(link.DangerousActionType!));
                break;
        }
    }

    /// continuous mode maps the pointer through the per-slot geometry the
    /// tile renderer already uses. Both end in the same PDF content-space
    /// rect containment, so a link behaves identically in either mode.
    /// </summary>
    internal PdfLink? HitTestLinkForEvent(PointerEventArgs e)
    {
        if (!_mapping.TryMapPointerToContent(e, out var pageNumber, out var pdfX, out var pdfY))
            return null;
        var links = _viewer.PageCaches.Links(pageNumber);
        return links.Count == 0 ? null : FindLinkAt(links, pdfX, pdfY);
    }



    /// <summary>The link with a box at a point of its page, in PDF content points: a link over two lines has two.</summary>
    internal static PdfLink? FindLinkAt(IReadOnlyList<PdfLink> links, double pdfX, double pdfY)
    {
        foreach (var link in links)
        {
            foreach (var r in link.Boxes)
            {
                if (pdfX >= r.Left && pdfX <= r.Right &&
                    pdfY >= r.Bottom && pdfY <= r.Top)
                    return link;
            }
        }
        return null;
    }



    /// <summary>Last link the pointer hovered, for hover enter/exit edge detection (#625).</summary>
    private PdfLink? _lastHoveredLink;

    internal void UpdateLinkHoverState(PdfLink? link)
    {
        // The LinkHovered STATUS event only fires on a genuine enter/exit.
        if (ReferenceEquals(link, _lastHoveredLink))
            return;
        _lastHoveredLink = link;

        if (link == null)
        {
            _viewer.RaiseLinkHovered( new LinkHoveredEventArgs(null));
            return;
        }

        var displayText = link.Kind switch
        {
            PdfLinkKind.ExternalUri => link.Uri,
            PdfLinkKind.InternalDestination => MessageText.Format(Messages.GoToPage2, link.DestinationPage),
            PdfLinkKind.Dangerous => Messages.BlockedLink2,
            _ => null
        };
        _viewer.RaiseLinkHovered( new LinkHoveredEventArgs(displayText));
    }
}
