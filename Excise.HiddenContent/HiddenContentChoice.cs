namespace Excise.Core.HiddenContent;

/// <summary>What the Hidden Content panel offers to remove, one checkbox each (#2688).</summary>
internal enum HiddenContentChoice
{
    BackgroundColoredText,
    InvisibleText,
    ClippedText,
    ScanTextLayer,
    HiddenFields,
    PrintOnlyFields,
    HiddenComments,
    PrintOnlyComments,
    HiddenLayers,
    PrintOnlyLayers,
    ExtendedLayerContent,
    TextOutsidePage,
    PicturesOutsidePage,
    DrawingsOutsidePage,
    PrinterMarks,
    Attachments,
    Scripts,
    DocumentDetails,
}

internal static class HiddenContentChoices
{
    /// <summary>
    /// The choice that removes <paramref name="finding"/>. Null for covered text: taking it out can change how the
    /// page looks, so it is marked for redaction instead.
    /// </summary>
    public static HiddenContentChoice? For(HiddenContentFinding finding) => finding.Kind switch
    {
        HiddenContentKind.HiddenField => finding.IsForPaper ? HiddenContentChoice.PrintOnlyFields : HiddenContentChoice.HiddenFields,
        HiddenContentKind.HiddenAnnotation => finding.IsForPaper ? HiddenContentChoice.PrintOnlyComments : HiddenContentChoice.HiddenComments,
        HiddenContentKind.Attachment => HiddenContentChoice.Attachments,
        HiddenContentKind.Script => HiddenContentChoice.Scripts,
        HiddenContentKind.DocumentDetail => HiddenContentChoice.DocumentDetails,
        var kind => ForContent(kind),
    };

    /// <summary>
    /// Whether to tick it to begin with. Not what is meant for paper, and not a scan's text, without which nobody
    /// can search the scan or copy from it.
    /// </summary>
    public static bool IsTickedAtFirst(HiddenContentChoice choice) => choice is not (
        HiddenContentChoice.ScanTextLayer or HiddenContentChoice.PrintOnlyFields or HiddenContentChoice.PrintOnlyComments
        or HiddenContentChoice.PrintOnlyLayers or HiddenContentChoice.PrinterMarks);

    /// <summary>The kinds of page content that <paramref name="choices"/> cover.</summary>
    internal static HashSet<HiddenContentKind> ContentKinds(IReadOnlySet<HiddenContentChoice> choices) =>
        [.. Enum.GetValues<HiddenContentKind>().Where(k => ForContent(k) is { } choice && choices.Contains(choice))];

    private static HiddenContentChoice? ForContent(HiddenContentKind kind) => kind switch
    {
        HiddenContentKind.BackgroundColoredText => HiddenContentChoice.BackgroundColoredText,
        HiddenContentKind.InvisibleText => HiddenContentChoice.InvisibleText,
        HiddenContentKind.ClippedText => HiddenContentChoice.ClippedText,
        HiddenContentKind.ScanTextLayer => HiddenContentChoice.ScanTextLayer,
        HiddenContentKind.LayerNotShown => HiddenContentChoice.HiddenLayers,
        HiddenContentKind.LayerOnlyPrinted => HiddenContentChoice.PrintOnlyLayers,
        HiddenContentKind.ExtendedLayerContent => HiddenContentChoice.ExtendedLayerContent,
        HiddenContentKind.TextOutsidePage => HiddenContentChoice.TextOutsidePage,
        HiddenContentKind.PictureOutsidePage => HiddenContentChoice.PicturesOutsidePage,
        HiddenContentKind.DrawingOutsidePage => HiddenContentChoice.DrawingsOutsidePage,
        HiddenContentKind.PrinterMarks => HiddenContentChoice.PrinterMarks,
        _ => null,
    };
}
