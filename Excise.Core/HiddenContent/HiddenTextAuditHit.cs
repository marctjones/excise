using Excise.Core.Primitives;

namespace Excise.Core.HiddenContent;

/// <summary>One hidden-text audit hit from <see cref="PageContentWalk"/>.</summary>
/// <param name="IsScanText">The searchable text of a scanned page, with no dark box over it (#1669).</param>
internal sealed record HiddenTextAuditHit(string Text, PdfRectangle Area, string HiddenBy, PdfRectangle? ObstructionBox, bool IsScanText = false);
