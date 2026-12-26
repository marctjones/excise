using System.CommandLine;

namespace Excise.Cli.Commands;

/// <summary>The mutually exclusive width-policy flags of <c>excise redact</c>.</summary>
internal static class RedactCommandWidthOptions
{
    internal static (
        Option<bool> CloseWidth,
        Option<bool> FixedMarker,
        Option<bool> PreserveLayout,
        Option<bool> QuantizeGap,
        Option<bool> OvershootBox) Build()
    {
        var closeWidthOption = new Option<bool>("--close-width")
        {
            Description = "Close the width gap so the removed text's width can't be recovered (moves " +
                "surviving text), and draw NO covering box (#1725: the box would itself be a residue " +
                "oracle). #1715 measured this at 0% recall@5 vs 91% when the width is kept.",
            DefaultValueFactory = _ => false,
        };
        var fixedMarkerOption = new Option<bool>("--fixed-marker")
        {
            Description = "Close the width gap like --close-width AND draw a covering box of ONE " +
                "CONTENT-INDEPENDENT SIZE, so the redaction stays visibly marked (#1725) without the " +
                "box's width leaking the removed run's length (#1715: 0% recall@5, same as --close-width, " +
                "with a mark). The line keeps exactly the marker's width, so the box covers none of the " +
                "text that follows it. The line reflows; a centred, right-aligned or justified line keeps " +
                "its alignment, with the box moved along with it. What --profile maximum uses.",
            DefaultValueFactory = _ => false,
        };
        var preserveLayoutOption = new Option<bool>("--preserve-layout")
        {
            Description = "Keep the removed text's advance so nothing on the line moves, and draw the " +
                "covering box to the removed text's EXACT extent. Both the kept gap and the box state " +
                "how wide the removed text was: #1715 recovered 91% of names at rank 5 from that " +
                "width. The default (--overshoot-box) keeps the same layout with a widened box.",
            DefaultValueFactory = _ => false,
        };
        var quantizeGapOption = new Option<bool>("--quantize-gap")
        {
            Description = "Keep a gap where the removed text was, rounded UP to a whole em of its size, " +
                "so the layout states only a bucket, not the exact width (#1754); the rest of the line " +
                "moves right by at most one em. Draws no covering box. A line with no room to grow has " +
                "its gap closed fully instead, and says so. Weaker than --close-width: a bucket still " +
                "narrows the candidates.",
            DefaultValueFactory = _ => false,
        };
        var overshootBoxOption = new Option<bool>("--overshoot-box")
        {
            Description = "The default (standard profile): nothing on the page moves. Round the " +
                "covering box's width UP to a whole em, growing into the space beside it without " +
                "covering neighbouring text, so the box stops being a ruler for the removed " +
                "string's length (#1189). NOTE: this blurs only the RENDERED width -- the content " +
                "stream still carries the removed run's advance, so a determined analyst with the " +
                "font metrics can still measure how wide the removed text was. --profile maximum, " +
                "--fixed-marker or --close-width close that, at the cost of reflowing the line.",
            DefaultValueFactory = _ => false,
        };
        return (closeWidthOption, fixedMarkerOption, preserveLayoutOption, quantizeGapOption, overshootBoxOption);
    }
}
