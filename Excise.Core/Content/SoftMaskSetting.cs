using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Content;

/// <summary>
/// A soft mask an ExtGState set (§11.6.5): the <c>/SMask</c> entry as written, and the CTM and
/// text state at that <c>gs</c>, which its group is drawn with (§11.6.5.1, #2432). Immutable;
/// q/Q restore it by reference, so a consumer can cache what it derives on it.
/// </summary>
internal sealed class SoftMaskSetting(PdfObject mask, ContentTransform ctm, ContentStreamWalker.TextStateSnapshot text)
{
    /// <summary>The <c>/SMask</c> value: a soft-mask dictionary or a reference to one.</summary>
    public PdfObject Mask { get; } = mask;

    public ContentTransform Ctm { get; } = ctm;

    public ContentStreamWalker.TextStateSnapshot Text { get; } = text;

    /// <summary>A consumer's derived value, cached on the setting it came from.</summary>
    internal object? Derived { get; set; }
}
