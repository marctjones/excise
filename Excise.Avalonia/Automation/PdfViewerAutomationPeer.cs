using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Localization;
using Excise.Objects.Localization;
using Excise.Objects.Primitives;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Avalonia.Automation;

/// <summary>
/// Automation peer for <see cref="PdfViewerControl"/> (issue #631).
///
/// <para>
/// The rendered PDF page is an opaque bitmap to assistive technology: the
/// viewer's visual children are an <c>Image</c> and overlay <c>Canvas</c>es,
/// none of which carry the document's text. This peer inserts synthetic
/// children, in this order:
/// </para>
/// <list type="number">
/// <item><see cref="PdfPageTextAutomationPeer"/>: the page text, one child
/// per line, with headings, lists and tables holding their lines (#2407);</item>
/// <item>one <see cref="PdfLinkAutomationPeer"/> per link, in reading order,
/// which a screen reader can follow (#2406);</item>
/// <item>one <see cref="PdfCommentAutomationPeer"/> per comment (#2406);</item>
/// <item>one <see cref="PdfAltTextAutomationPeer"/> per <c>/Alt</c>
/// description and one <see cref="PdfActualTextAutomationPeer"/> per
/// <c>/ActualText</c> the text layer does not already carry;</item>
/// <item><see cref="PdfSelectionAutomationPeer"/>: a polite live region that
/// announces the text the user selected (#2407).</item>
/// </list>
/// <para>
/// Avalonia 12 has no text pattern, so these are what a screen reader's
/// next/previous-item keys walk through.
/// </para>
/// </summary>
internal sealed class PdfViewerAutomationPeer : ControlAutomationPeer
{
    private readonly PdfViewerControl _viewer;
    private PdfPageTextAutomationPeer? _textPeer;
    private readonly PdfSelectionAutomationPeer _selectionPeer = new();
    private List<PdfLinkAutomationPeer> _linkPeers = new();
    private List<PdfCommentAutomationPeer> _commentPeers = new();
    private List<PdfAltTextAutomationPeer> _altPeers = new();
    private List<PdfActualTextAutomationPeer> _actualTextPeers = new();

    public PdfViewerAutomationPeer(PdfViewerControl viewer)
        : base(viewer)
    {
        _viewer = viewer;
        viewer.TextSelected += (_, e) => _selectionPeer.SetSelection(e.Text);
    }

    protected override AutomationControlType GetAutomationControlTypeCore() =>
        AutomationControlType.Document;

    protected override IReadOnlyList<AutomationPeer>? GetChildrenCore()
    {
        _textPeer ??= new PdfPageTextAutomationPeer(_viewer);
        SyncDescriptionPeers();

        var result = new List<AutomationPeer> { _textPeer };
        result.AddRange(_linkPeers);
        result.AddRange(_commentPeers);
        result.AddRange(_altPeers);
        result.AddRange(_actualTextPeers);
        result.Add(_selectionPeer);
        var baseChildren = base.GetChildrenCore();
        if (baseChildren != null)
            result.AddRange(baseChildren);
        return result;
    }

    /// <summary>
    /// Rebuild the synthetic children (links, comments, <c>/Alt</c>
    /// descriptions, <c>/ActualText</c> replacements) whose page sets changed.
    /// Peer instances are kept stable while their data is unchanged so
    /// assistive technology retains element identity across unrelated
    /// refreshes. Returns true when the children actually changed.
    /// </summary>
    private bool SyncDescriptionPeers()
    {
        // Non-short-circuit: all sets must be brought current.
        return SyncPeerList(_viewer.GetAccessibleLinks(), ref _linkPeers,
                   (link, i) => new PdfLinkAutomationPeer(_viewer, link, i), static p => p.Link)
             | SyncPeerList(_viewer.GetAccessibleComments(), ref _commentPeers,
                   (comment, i) => new PdfCommentAutomationPeer(_viewer, comment, i), static p => p.Comment)
             | SyncPeerList(_viewer.GetAccessibleAltTexts(), ref _altPeers,
                   static (text, i) => new PdfAltTextAutomationPeer(text, i), static p => p.Description)
             | SyncPeerList(_viewer.GetAccessibleActualTexts(), ref _actualTextPeers,
                   static (text, i) => new PdfActualTextAutomationPeer(text, i), static p => p.Description);
    }

    private static bool SyncPeerList<TItem, TPeer>(
        IReadOnlyList<TItem> items,
        ref List<TPeer> peers,
        Func<TItem, int, TPeer> create,
        Func<TPeer, TItem> itemOf)
    {
        if (items.Count == peers.Count)
        {
            bool same = true;
            for (int i = 0; i < items.Count; i++)
            {
                if (!EqualityComparer<TItem>.Default.Equals(items[i], itemOf(peers[i])))
                {
                    same = false;
                    break;
                }
            }
            if (same)
                return false;
        }

        var replacement = new List<TPeer>(items.Count);
        for (int i = 0; i < items.Count; i++)
            replacement.Add(create(items[i], i));
        peers = replacement;
        return true;
    }

    /// <summary>
    /// Called by the viewer when the current page's content changed (page
    /// navigation, document swap, a content rewrite such as redaction, or an
    /// annotation edit). The page-text child re-reads its lines and raises
    /// its own children-changed event; this peer raises one when its link,
    /// comment or description sets changed. Invalidation matters:
    /// <see cref="ControlAutomationPeer"/> caches the children list, so without
    /// <see cref="ControlAutomationPeer.InvalidateChildren"/> a page change
    /// would keep serving the previous page's peers forever.
    /// </summary>
    internal void NotifyPageTextChanged()
    {
        _textPeer?.NotifyTextChanged();
        if (SyncDescriptionPeers())
            InvalidateChildren();
    }
}

/// <summary>
/// Base for the synthetic (control-less) peers this viewer adds: they exist
/// only for assistive technology, so unlike Avalonia's unrealized peers they
/// are content and control elements, and they accept the parent the tree
/// gives them.
///
/// <para>
/// A peer that knows where its content is on the page reports that place
/// (#2477): <see cref="Placement"/> names the page rectangle, and the bounds are
/// mapped to the visual root on every call, so they follow scrolling and zoom
/// with no event to miss. Without a place, or while the page is not laid out,
/// a peer reports its parent's bounds, as Avalonia's unrealized peers do.
/// </para>
/// </summary>
internal abstract class PdfSyntheticAutomationPeer : UnrealizedElementAutomationPeer
{
    private AutomationPeer? _parent;

    /// <summary>Where this peer's content is, or <see cref="PeerPlacement.None"/>.</summary>
    private protected virtual PeerPlacement Placement => PeerPlacement.None;

    protected override Rect GetBoundingRectangleCore() =>
        PlacedBounds() ?? base.GetBoundingRectangleCore();

    // An element scrolled out of view is offscreen; one with no place of its
    // own is where its parent is.
    protected override bool IsOffscreenCore() =>
        PlacedBounds() is { } bounds
            ? Placement.Viewer!.IsAccessibleRectOffscreen(bounds)
            : _parent?.IsOffscreen() ?? false;

    private Rect? PlacedBounds()
    {
        var placement = Placement;
        if (placement.Viewer == null)
            return null;
        return placement.Viewer.GetAccessibleClientBounds(placement.WholePage ? null : placement.Rect);
    }

    protected override string? GetAcceleratorKeyCore() => null;

    protected override string? GetAccessKeyCore() => null;

    protected override AutomationPeer? GetLabeledByCore() => null;

    protected override AutomationPeer? GetParentCore() => _parent;

    // The base UnrealizedElementAutomationPeer refuses parents (returns
    // false), which orphans the peer. ControlAutomationPeer's child wiring
    // calls TrySetParent on every child it returns, so accepting here is what
    // links this synthetic node into the tree.
    protected override bool TrySetParent(AutomationPeer? parent)
    {
        _parent = parent;
        return true;
    }

    /// <summary>Parent a synthetic child of another synthetic peer.</summary>
    internal void AttachTo(AutomationPeer parent) => _parent = parent;

    protected override bool IsContentElementCore() => true;
    protected override bool IsControlElementCore() => true;
}

/// <summary>
/// The current page's text (issues #631, #2407): a group with one
/// <see cref="PdfTextLineAutomationPeer"/> per line in reading order, so a
/// screen reader steps through the page with its next/previous-item keys
/// instead of hearing one block. On a tagged page a heading, list or table
/// peer stands where its lines were and holds them (see
/// <see cref="PdfViewerControl.GetAccessibleTextItems"/>).
///
/// <para>
/// The lines come from the same pipeline text-selection copy uses:
/// <c>Excise.Core</c> letter extraction in reading order, or the tagged
/// <c>/ActualText</c> sequence where the document supplies one.
/// </para>
/// </summary>
internal sealed class PdfPageTextAutomationPeer : PdfSyntheticAutomationPeer
{
    private readonly PdfViewerControl _viewer;
    private IReadOnlyList<AccessibleTextItem>? _items;
    private List<AutomationPeer> _children = new();

    public PdfPageTextAutomationPeer(PdfViewerControl viewer)
    {
        _viewer = viewer;
    }

    // The page itself, so lines of no known place are on the page and not the
    // whole viewport.
    private protected override PeerPlacement Placement => PeerPlacement.Page(_viewer);

    protected override string? GetNameCore() =>
        _viewer.Document == null ? Messages.NoDocument : MessageText.Format(Messages.Page2, _viewer.CurrentPage);

    protected override AutomationControlType GetAutomationControlTypeCore() =>
        AutomationControlType.Group;

    protected override string GetClassNameCore() => "PdfPageText";

    protected override string GetAutomationIdCore() => "PdfPageTextContent";

    protected override string GetLocalizedControlTypeCore() => Messages.PageText;

    protected override IReadOnlyList<AutomationPeer> GetOrCreateChildrenCore()
    {
        Sync();
        return _children;
    }

    /// <summary>The page text as one string, lines joined with spaces. Used by tests.</summary>
    internal string FlatText() => string.Join(" ", Descendants(this)
        .Where(p => p is PdfTextLineAutomationPeer or PdfStructRoleAutomationPeer { HasChildren: false })
        .Select(p => p.GetName()));

    private static IEnumerable<AutomationPeer> Descendants(AutomationPeer peer)
    {
        foreach (var child in peer.GetChildren())
        {
            yield return child;
            foreach (var d in Descendants(child))
                yield return d;
        }
    }

    /// <summary>Bring the children up to date. Returns true when they changed.</summary>
    private bool Sync()
    {
        var items = _viewer.GetAccessibleTextItems();
        if (_items != null && items.SequenceEqual(_items))
            return false;

        var children = new List<AutomationPeer>(items.Count);
        int line = 0;
        foreach (var item in items)
        {
            PdfSyntheticAutomationPeer peer = item.Node is { } node
                ? new PdfStructRoleAutomationPeer(_viewer, node, item.Bounds)
                : new PdfTextLineAutomationPeer(_viewer, item.Line, line++, item.Bounds);
            peer.AttachTo(this);
            children.Add(peer);
        }
        _items = items;
        _children = children;
        return true;
    }

    internal void NotifyTextChanged()
    {
        RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, null, GetName());
        if (Sync())
            RaiseChildrenChangedEvent();
    }
}

/// <summary>One line of the page text (#2407).</summary>
internal sealed class PdfTextLineAutomationPeer : PdfSyntheticAutomationPeer
{
    private readonly PdfViewerControl _viewer;
    private readonly string _text;
    private readonly int _index;
    private readonly PdfRectangle? _bounds;

    public PdfTextLineAutomationPeer(PdfViewerControl viewer, string text, int index, PdfRectangle? bounds)
    {
        _viewer = viewer;
        _text = text;
        _index = index;
        _bounds = bounds;
    }

    private protected override PeerPlacement Placement => PeerPlacement.At(_viewer, _bounds);

    protected override string? GetNameCore() => _text;

    protected override AutomationControlType GetAutomationControlTypeCore() =>
        AutomationControlType.Text;

    protected override string GetClassNameCore() => "PdfTextLine";

    protected override string GetAutomationIdCore() => $"PdfTextLine{_index}";
}

/// <summary>
/// A link on the current page (#2406). Named for what it says (its
/// <c>/Contents</c>, its tagged <c>/Link</c> text, or the text under it), with
/// where it goes as help text. <see cref="Invoke"/> follows it through the
/// same events a click raises, so the host's link policy applies.
/// </summary>
internal sealed class PdfLinkAutomationPeer : PdfSyntheticAutomationPeer, IInvokeProvider
{
    private readonly PdfViewerControl _viewer;
    private readonly int _index;

    public PdfLinkAutomationPeer(PdfViewerControl viewer, AccessibleLink link, int index)
    {
        _viewer = viewer;
        Link = link;
        _index = index;
    }

    /// <summary>The link this peer exposes.</summary>
    public AccessibleLink Link { get; }

    private protected override PeerPlacement Placement => PeerPlacement.At(_viewer, Link.Link.Rect);

    protected override string? GetNameCore() => Link.Name;

    protected override string? GetHelpTextCore() => Link.Target;

    protected override AutomationControlType GetAutomationControlTypeCore() =>
        AutomationControlType.Hyperlink;

    protected override string GetClassNameCore() => "PdfLink";

    protected override string GetAutomationIdCore() => $"PdfLink{_index}";

    public void Invoke() => _viewer.ActivateLink(Link.Link);
}

/// <summary>
/// A comment on the current page (#2406): "Comment by {author}: {text}".
/// </summary>
internal sealed class PdfCommentAutomationPeer : PdfSyntheticAutomationPeer
{
    private readonly PdfViewerControl _viewer;
    private readonly int _index;

    public PdfCommentAutomationPeer(PdfViewerControl viewer, AccessibleComment comment, int index)
    {
        _viewer = viewer;
        Comment = comment;
        _index = index;
    }

    /// <summary>The comment this peer exposes.</summary>
    public AccessibleComment Comment { get; }

    private protected override PeerPlacement Placement => PeerPlacement.At(_viewer, Comment.Rect);

    protected override string? GetNameCore() => Comment.Name;

    protected override string? GetHelpTextCore() => Comment.Subtype switch
    {
        PdfAnnotationSubtype.Text => Messages.Kind_Note,
        PdfAnnotationSubtype.FreeText => Messages.Kind_TextBox,
        PdfAnnotationSubtype.StrikeOut => Messages.Kind_Strikethrough,
        var other => other.ToString(),
    };

    protected override AutomationControlType GetAutomationControlTypeCore() =>
        AutomationControlType.Text;

    protected override string GetClassNameCore() => "PdfComment";

    protected override string GetAutomationIdCore() => $"PdfComment{_index}";

    protected override string GetLocalizedControlTypeCore() => Messages.Comment;
}

/// <summary>
/// A polite live region holding the text the user selected (#2407), so a
/// screen-reader user hears what Copy will copy. Empty when nothing is selected.
/// </summary>
internal sealed class PdfSelectionAutomationPeer : PdfSyntheticAutomationPeer
{
    // Long selections are announced by their start; the clipboard gets all of it.
    private const int MaxAnnouncedLength = 300;

    private string _name = string.Empty;

    internal void SetSelection(string? text)
    {
        string trimmed = string.Join(" ",
            (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        string name = trimmed.Length == 0 ? string.Empty
            : trimmed.Length <= MaxAnnouncedLength ? MessageText.Format(Messages.Selected, trimmed)
            : MessageText.Format(Messages.Selected2, trimmed[..MaxAnnouncedLength]);
        if (name == _name)
            return;
        string old = _name;
        _name = name;
        RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, old, name);
    }

    protected override string? GetNameCore() => _name;

    protected override AutomationLiveSetting GetLiveSettingCore() => AutomationLiveSetting.Polite;

    protected override AutomationControlType GetAutomationControlTypeCore() =>
        AutomationControlType.Text;

    protected override string GetClassNameCore() => "PdfSelection";

    protected override string GetAutomationIdCore() => "PdfSelection";

    protected override string GetLocalizedControlTypeCore() => Messages.Selection;
}

/// <summary>
/// Common base for the synthetic (control-less) peers that each carry one
/// piece of structure-tree text from the current page (issue #631). The text
/// is fixed at construction; page changes replace the peer set (see
/// <see cref="PdfViewerAutomationPeer.NotifyPageTextChanged"/>), which raises
/// a children-changed event so assistive technology re-reads.
/// </summary>
internal abstract class PdfStructTextAutomationPeer : PdfSyntheticAutomationPeer
{
    protected PdfStructTextAutomationPeer(string description)
    {
        Description = description;
    }

    /// <summary>The structure-tree text this peer announces.</summary>
    public string Description { get; }

    protected override string? GetNameCore() => Description;
}

/// <summary>
/// Synthetic peer that carries one tagged-PDF <c>/Alt</c> alternative
/// description from the current page's structure tree (issue #631). Figures
/// and images contribute nothing to the extractable text layer, so without
/// these peers a described image is silent to screen readers even in a
/// properly tagged document.
/// </summary>
internal sealed class PdfAltTextAutomationPeer : PdfStructTextAutomationPeer
{
    private readonly int _index;

    public PdfAltTextAutomationPeer(string description, int index)
        : base(description)
    {
        _index = index;
    }

    protected override AutomationControlType GetAutomationControlTypeCore() =>
        AutomationControlType.Image;

    protected override string GetClassNameCore() => "PdfFigureAltText";

    protected override string GetAutomationIdCore() => $"PdfFigureAltText{_index}";

    protected override string GetLocalizedControlTypeCore() => Messages.FigureDescription;
}

/// <summary>
/// Synthetic peer that carries one tagged-PDF <c>/ActualText</c> replacement
/// text from the current page's structure tree (issue #631). <c>/ActualText</c>
/// (ISO 32000-2 §14.9.4) is the author's statement of what a content span
/// really says when its glyphs extract wrong — hyphenation rejoins, ligature
/// or symbol substitutions, stylized text. Only replacements the extractable
/// text layer does not already carry are exposed (see
/// <see cref="PdfViewerControl.GetAccessibleActualTexts"/>), so a screen
/// reader never hears the same content twice; in-place substitution inside
/// the page-text stream awaits MCID-to-letter mapping from Excise.Core.
/// </summary>
internal sealed class PdfActualTextAutomationPeer : PdfStructTextAutomationPeer
{
    private readonly int _index;

    public PdfActualTextAutomationPeer(string description, int index)
        : base(description)
    {
        _index = index;
    }

    protected override AutomationControlType GetAutomationControlTypeCore() =>
        AutomationControlType.Text;

    protected override string GetClassNameCore() => "PdfActualText";

    protected override string GetAutomationIdCore() => $"PdfActualText{_index}";

    protected override string GetLocalizedControlTypeCore() => Messages.ReplacementText;
}

/// <summary>
/// Synthetic peer for one structurally significant tagged-PDF element on the
/// current page: a heading, list, list item, table, row or cell (issues #631,
/// #2407). It maps the PDF structure role to the nearest Avalonia
/// <see cref="AutomationControlType"/>, a spoken localized control type and a
/// heading level, so a screen reader can jump between headings. Lists hold
/// their items and tables their rows and cells, each with its position in the
/// set ("row 2 of 5"). A leaf's Name is its text (<c>/ActualText</c>, then
/// <c>/Alt</c>, then its marked-content glyphs).
/// </summary>
internal sealed class PdfStructRoleAutomationPeer : PdfSyntheticAutomationPeer
{
    private readonly PdfViewerControl _viewer;
    private readonly AccessibleStructNode _node;
    private readonly PdfRectangle? _bounds;
    private List<AutomationPeer>? _children;

    public PdfStructRoleAutomationPeer(PdfViewerControl viewer, AccessibleStructNode node, PdfRectangle? bounds = null)
    {
        _viewer = viewer;
        _node = node;
        _bounds = bounds;
    }

    // A top-level element is where the lines it holds are; a nested one (an
    // item, a row, a cell) is where its parent is.
    private protected override PeerPlacement Placement => PeerPlacement.At(_viewer, _bounds);

    /// <summary>The structure node this peer exposes.</summary>
    public AccessibleStructNode Node => _node;

    /// <summary>The structure role this peer exposes. Used by tests.</summary>
    public AccessibleStructRole Role => _node.Role;

    /// <summary>The heading level (1–6), or 0 for non-headings. Used by tests.</summary>
    public int HeadingLevel => _node.HeadingLevel;

    /// <summary>Whether this element holds nested structure elements.</summary>
    public bool HasChildren => Children().Count > 0;

    protected override IReadOnlyList<AutomationPeer> GetOrCreateChildrenCore() => Children();

    private List<AutomationPeer> Children()
    {
        if (_children != null)
            return _children;
        _children = new List<AutomationPeer>();
        foreach (var child in _viewer.GetAccessibleStructChildren(_node.Id))
        {
            var peer = new PdfStructRoleAutomationPeer(_viewer, child);
            peer.AttachTo(this);
            _children.Add(peer);
        }
        return _children;
    }

    // A container announces its role and its children; its own text is theirs
    // joined, and reading it as the container's name would say everything twice.
    protected override string? GetNameCore() => HasChildren ? null : _node.Text;

    protected override AutomationControlType GetAutomationControlTypeCore() =>
        _node.Role switch
        {
            AccessibleStructRole.Heading => AutomationControlType.Text,
            AccessibleStructRole.List => AutomationControlType.List,
            AccessibleStructRole.ListItem => AutomationControlType.ListItem,
            AccessibleStructRole.Table => AutomationControlType.Table,
            AccessibleStructRole.TableRow => AutomationControlType.DataItem,
            AccessibleStructRole.TableHeaderCell => AutomationControlType.Header,
            AccessibleStructRole.TableCell => AutomationControlType.Text,
            _ => AutomationControlType.Text,
        };

    protected override string GetLocalizedControlTypeCore() =>
        _node.Role switch
        {
            AccessibleStructRole.Heading =>
                _node.HeadingLevel >= 1 ? MessageText.Format(Messages.HeadingLevel, _node.HeadingLevel) : Messages.Heading,
            AccessibleStructRole.List => Messages.List,
            AccessibleStructRole.ListItem => Messages.ListItem,
            AccessibleStructRole.Table => Messages.Table,
            AccessibleStructRole.TableRow => Messages.TableRow,
            AccessibleStructRole.TableHeaderCell => Messages.TableHeaderCell,
            AccessibleStructRole.TableCell => Messages.TableCell,
            _ => Messages.Content,
        };

    // A bare /H has no level, and platforms read level 0 as "not a heading",
    // so it is exposed as level 1.
    protected override int GetHeadingLevelCore() =>
        _node.Role != AccessibleStructRole.Heading ? 0 : Math.Max(1, _node.HeadingLevel);

    protected override int GetPositionInSetCore() =>
        _node.PositionInSet > 0 ? _node.PositionInSet : base.GetPositionInSetCore();

    protected override int GetSizeOfSetCore() =>
        _node.SizeOfSet > 0 ? _node.SizeOfSet : base.GetSizeOfSetCore();

    protected override string GetClassNameCore() => "PdfStructRole";

    protected override string GetAutomationIdCore() => $"PdfStructRole{_node.Id}";
}

/// <summary>
/// Where a synthetic peer's content is (#2477): a rectangle of the viewer's
/// current page, the whole page, or nowhere of its own.
/// </summary>
internal readonly record struct PeerPlacement(PdfViewerControl? Viewer, PdfRectangle Rect, bool WholePage)
{
    /// <summary>No place of its own: the peer reports its parent's bounds.</summary>
    public static PeerPlacement None => default;

    /// <summary>The whole current page.</summary>
    public static PeerPlacement Page(PdfViewerControl viewer) => new(viewer, default, true);

    /// <summary>A rectangle of the current page in content-stream points, or none when null.</summary>
    public static PeerPlacement At(PdfViewerControl viewer, PdfRectangle? rect) =>
        rect is { } r ? new(viewer, r, false) : None;
}
