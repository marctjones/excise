namespace Excise.Avalonia.Controls;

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
