using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// The operands of a colour-setting operator, the colour space name they were read in, and
/// the colour they produced. A re-conversion applies only while the state still holds that
/// colour in that space, so a later <c>rg</c> or <c>cs</c> is never overwritten (#2224).
/// </summary>
internal sealed record ColorOperandSource(string ColorSpace, IReadOnlyList<Excise.Objects.Primitives.PdfObject> Operands, SKColor Produced);
