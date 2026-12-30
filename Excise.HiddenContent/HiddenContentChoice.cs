namespace Excise.HiddenContent;

/// <summary>What the Hidden Content panel offers to remove, one checkbox each (#2688).</summary>
internal enum HiddenContentChoice
{
    BackgroundColoredText,
    InvisibleText,
    ClippedText,
    ScanTextLayer,
    ScanTextOnBlank,
    TransparentPictures,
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
    /// can search the scan or copy from it. Text on a blank place can be honest text that is out of place.
    /// </summary>
    public static bool IsTickedAtFirst(HiddenContentChoice choice) => choice is not (
        HiddenContentChoice.ScanTextLayer or HiddenContentChoice.ScanTextOnBlank or HiddenContentChoice.PrintOnlyFields or HiddenContentChoice.PrintOnlyComments
        or HiddenContentChoice.PrintOnlyLayers or HiddenContentChoice.PrinterMarks);

    /// <summary>
    /// The kinds of page content that <paramref name="choices"/> cover. All of a scan's text includes what is on a
    /// blank place.
    /// </summary>
    internal static HashSet<HiddenContentKind> ContentKinds(IReadOnlySet<HiddenContentChoice> choices) =>
        [.. Enum.GetValues<HiddenContentKind>().Where(k => (ForContent(k) is { } choice && choices.Contains(choice))
            || (k == HiddenContentKind.ScanTextOnBlank && choices.Contains(HiddenContentChoice.ScanTextLayer)))];

    private static HiddenContentChoice? ForContent(HiddenContentKind kind) => kind switch
    {
        HiddenContentKind.BackgroundColoredText => HiddenContentChoice.BackgroundColoredText,
        HiddenContentKind.InvisibleText => HiddenContentChoice.InvisibleText,
        HiddenContentKind.ClippedText => HiddenContentChoice.ClippedText,
        HiddenContentKind.ScanTextLayer => HiddenContentChoice.ScanTextLayer,
        HiddenContentKind.ScanTextOnBlank => HiddenContentChoice.ScanTextOnBlank,
        HiddenContentKind.TransparentPicture => HiddenContentChoice.TransparentPictures,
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
