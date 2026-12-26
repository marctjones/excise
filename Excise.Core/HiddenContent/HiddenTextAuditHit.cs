using Excise.Core.Primitives;

namespace Excise.Core.HiddenContent;

/// <summary>One hidden-text audit hit from <see cref="PageContentWalk"/>.</summary>
internal sealed record HiddenTextAuditHit(string Text, PdfRectangle Area, string HiddenBy, PdfRectangle? ObstructionBox);
