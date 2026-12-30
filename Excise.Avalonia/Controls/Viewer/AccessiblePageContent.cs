using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Avalonia.Controls;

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
