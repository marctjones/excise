using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Graphics state for rendering.
/// </summary>
internal class GraphicsState
{
    /// <summary>The resolved font at the <c>q</c> that pushed this state, restored by its <c>Q</c> (#986).</summary>
    public Fonts.ResolvedRenderFont? SavedFont { get; set; }

    public GraphicsState Clone() => new() { SavedFont = SavedFont };
}

/// <summary>
/// The operands of a colour-setting operator, the colour space name they were read in, and
/// the colour they produced. A re-conversion applies only while the state still holds that
/// colour in that space, so a later <c>rg</c> or <c>cs</c> is never overwritten (#2224).
/// </summary>
internal sealed record ColorOperandSource(string ColorSpace, IReadOnlyList<Excise.Core.Primitives.PdfObject> Operands, SKColor Produced);
