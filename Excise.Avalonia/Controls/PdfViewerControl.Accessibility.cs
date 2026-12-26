using Excise.Core.Document;
using Excise.Core.Text;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Accessibility support for the document content (issue #631): the tagged-PDF
/// structure tree's textual carriers for the current page — <c>/Alt</c>
/// alternative descriptions (figures/images contribute nothing to the
/// extractable text layer) and <c>/ActualText</c> replacement text
/// (ISO 32000-2 §14.9.4: the author-supplied text that assistive technology
/// should read <em>instead of</em> the raw glyphs, used where glyph
/// extraction is wrong — hyphenation rejoins, ligature or symbol
/// substitutions, stylized text) — and the role layer (headings, lists,
/// tables) with structure-based keyboard navigation.
///
/// <para>
/// Read-only over the one structure model, <see cref="PdfDocument.GetStructureTree"/>.
/// Replacement text is exposed as additional peers with a containment dedup
/// (see <see cref="GetAccessibleActualTexts"/>) so content is not announced twice.
/// </para>
/// </summary>
public partial class PdfViewerControl
{


    /// <summary>
    /// The <c>/Alt</c> alternative descriptions of tagged structure elements
    /// (typically <c>/Figure</c>) associated with the current page, in
    /// structure-tree order. Empty when no document is loaded, the document
    /// is untagged, or the page has no described figures.
    /// </summary>
    internal IReadOnlyList<string> GetAccessibleAltTexts() => _accessibility.GetAccessibleAltTexts();


    /// <summary>
    /// The <c>/ActualText</c> replacement texts of tagged structure elements
    /// associated with the current page, in structure-tree order — minus any
    /// the page text (<see cref="GetAccessibleReadingOrderText"/>) already carries.
    ///
    /// <para>
    /// A replacement whose marked content has glyphs on the page stands in the
    /// page text in their place (#2468). What is left is a replacement with no
    /// glyphs to stand for: text drawn as an image or as paths, or marked
    /// content that cannot be resolved. The dedup is containment-based, on
    /// whitespace-normalized text, so nothing is announced twice.
    /// </para>
    /// </summary>
    internal IReadOnlyList<string> GetAccessibleActualTexts() => _accessibility.GetAccessibleActualTexts();


    /// <summary>
    /// The current page's text in reading order (issue #631): the geometric
    /// reading order and line breaks text selection copies with, and each
    /// <c>/ActualText</c> in the place of the glyphs of the marked content it
    /// covers (#2468). When replacements cover every glyph, or the page has no
    /// glyphs, they are read in structure order instead.
    /// </summary>
    internal string GetAccessibleReadingOrderText() => _accessibility.GetAccessibleReadingOrderText();


    /// <summary>
    /// The structurally significant elements (headings, lists and list items,
    /// tables/rows/cells) on the current page in document order, each carrying
    /// its role and any text carrier (<c>/ActualText</c> then <c>/Alt</c>).
    /// Figures are deliberately excluded — they are already exposed as image
    /// description peers via <see cref="GetAccessibleAltTexts"/> — so a screen
    /// reader never hears a figure twice. Empty when the document is untagged.
    /// </summary>
    internal IReadOnlyList<AccessibleStructNode> GetAccessibleStructRoleNodes() => _accessibility.GetAccessibleStructRoleNodes();


    /// <summary>
    /// The structure element the last structure-navigation keystroke landed
    /// on (see <see cref="MoveToNextStructure"/>), or null before any
    /// navigation. Exposed for assistive-technology announcement and tests.
    /// </summary>
    internal AccessibleStructNode? CurrentStructureNavigationTarget => _accessibility.CurrentStructureNavigationTarget;


    /// <summary>
    /// Move the structure-navigation cursor to the next (or previous) node,
    /// optionally restricted to headings — the "next/previous heading"
    /// screen-reader convention (issue #631). Crosses page boundaries: if the
    /// target lives on another page the current page is changed so the landed
    /// element is on screen. Returns true when the cursor moved.
    /// </summary>
    /// <param name="backward">Search toward the document start.</param>
    /// <param name="headingsOnly">Only stop on heading elements.</param>
    internal bool MoveToNextStructure(bool backward, bool headingsOnly) => _accessibility.MoveToNextStructure(backward, headingsOnly);

}

/// <summary>
/// A structurally significant element of a tagged PDF's structure tree, mapped
/// to an accessibility role for the automation peer tree and structure-based
/// keyboard navigation (issue #631).
/// </summary>
/// <param name="Role">The accessibility role.</param>
/// <param name="HeadingLevel">1–6 for <c>/H1</c>–<c>/H6</c>; 0 for a bare
/// <c>/H</c> or a non-heading role.</param>
/// <param name="Text">The element's text carrier (<c>/ActualText</c> then
/// <c>/Alt</c>), or empty when the tagged PDF supplies neither.</param>
/// <param name="Page">The 1-based page the element belongs to.</param>
internal readonly record struct AccessibleStructNode(
    AccessibleStructRole Role,
    int HeadingLevel,
    string Text,
    int Page)
{
    /// <summary>This node's index in the document-wide node list.</summary>
    public int Id { get; init; } = -1;

    /// <summary>The <see cref="Id"/> of the nearest enclosing node, or -1 (#2407).</summary>
    public int Parent { get; init; } = -1;

    /// <summary>1-based position among same-role siblings (list items, rows, cells), or 0.</summary>
    public int PositionInSet { get; init; }

    /// <summary>The number of same-role siblings, or 0.</summary>
    public int SizeOfSet { get; init; }
}

/// <summary>Accessibility roles mapped from PDF structure element types (#631).</summary>
internal enum AccessibleStructRole
{
    Generic,
    Heading,
    List,
    ListItem,
    Table,
    TableRow,
    TableHeaderCell,
    TableCell,
    Figure,
}
