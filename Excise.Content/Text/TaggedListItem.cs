using Excise.Objects.Primitives;

namespace Excise.Content.Text;

/// <summary>A list item that text on a page belongs to.</summary>
/// <param name="Level">Its nesting, from 0.</param>
/// <param name="Number">Its place in a numbered list, from 1; null in a list with bullets.</param>
/// <param name="IsLabel">This text is the item's bullet or number, not its words.</param>
/// <param name="StartsOnOtherPage">The item began on an earlier page.</param>
internal sealed record TaggedListItem(PdfDictionary Item, int Level, int? Number, bool IsLabel, bool StartsOnOtherPage);
