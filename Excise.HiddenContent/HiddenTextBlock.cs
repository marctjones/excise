using Excise.Core.Primitives;

namespace Excise.Core.HiddenContent;

/// <summary>Hidden text of one page that belongs together: a word, a line or a block.</summary>
internal sealed record HiddenTextBlock(HiddenContentKind Kind, string Explanation, string Text, PdfRectangle Area);
