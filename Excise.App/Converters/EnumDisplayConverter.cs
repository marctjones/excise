using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Excise.App.Models;
using Excise.App.Services.Printing;
using Excise.Core.Editing;
using Excise.Core.Operations;
using Excise.Core.Encryption;
using Excise.Core.Text;
using Excise.Core.Redaction;

namespace Excise.App.Converters;

/// <summary>
/// Plain-language labels for the option enums shown in dialogs and Preferences
/// (#1998). Bindings still select the enum value, so stored settings and CLI
/// flags keep the identifiers; only what the user reads changes. UI wording
/// lives here, in the App layer, never in Excise.Core.
/// </summary>
internal sealed class EnumDisplayConverter : IValueConverter
{
    public static readonly EnumDisplayConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null ? null : Label(value);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    /// <summary>The label for <paramref name="value"/>; its identifier when no label is defined.</summary>
    public static string Label(object value) => TryLabel(value) ?? value.ToString() ?? string.Empty;

    /// <summary>The defined label, or null when <paramref name="value"/> has none (a new enum member).</summary>
    public static string? TryLabel(object value) => value switch
    {
        DocumentOpenMode v => v switch
        {
            DocumentOpenMode.Automatic => Strings.AutomaticDefault,
            DocumentOpenMode.NewWindow => Strings.NewWindow,
            DocumentOpenMode.NewTab => Strings.NewTab,
            DocumentOpenMode.ReplaceCurrent => Strings.ReplaceCurrentDocument,
            _ => null,
        },
        // The form-authoring toolbar's field types (#2431); Unknown is never offered.
        Excise.Core.Document.PdfFieldType v => v switch
        {
            Excise.Core.Document.PdfFieldType.Text => Strings.Text,
            Excise.Core.Document.PdfFieldType.Button => Strings.Checkbox,
            Excise.Core.Document.PdfFieldType.Choice => Strings.Choice,
            Excise.Core.Document.PdfFieldType.Signature => Strings.Signature,
            _ => null,
        },
        Excise.App.Services.Assistant.AssistantProvider v => v switch
        {
            Excise.App.Services.Assistant.AssistantProvider.Off => Strings.OffDefault,
            Excise.App.Services.Assistant.AssistantProvider.Claude => "Claude",
            Excise.App.Services.Assistant.AssistantProvider.LocalServer => Strings.AModelServer,
            _ => null,
        },
        // Each language in its own words, for a person who can't read the one on screen.
        InterfaceLanguage v => v switch
        {
            InterfaceLanguage.Computer => Strings.MatchSystemDefault,
            InterfaceLanguage.English => "English",
            InterfaceLanguage.French => "Français",
            InterfaceLanguage.German => "Deutsch",
            InterfaceLanguage.Spanish => "Español",
            InterfaceLanguage.Italian => "Italiano",
            InterfaceLanguage.BrazilianPortuguese => "Português (Brasil)",
            _ => null,
        },
        AppearanceMode v => v switch
        {
            AppearanceMode.System => Strings.MatchSystemDefault,
            AppearanceMode.Light => Strings.Light,
            AppearanceMode.Dark => Strings.Dark,
            _ => null,
        },
        PerformancePreset v => v switch
        {
            PerformancePreset.Lean => Strings.Lean,
            PerformancePreset.Balanced => Strings.BalancedDefault,
            PerformancePreset.Responsive => Strings.Responsive,
            PerformancePreset.Custom => Strings.Custom,
            _ => null,
        },
        ReadingOrderStrategy v => v switch
        {
            ReadingOrderStrategy.ColumnAware => Strings.ColumnByColumnDefault,
            ReadingOrderStrategy.Simple => Strings.TopToBottomLeftToRight,
            ReadingOrderStrategy.RawStream => Strings.AsStoredInTheFile,
            _ => null,
        },
        WhitespaceMode v => v switch
        {
            WhitespaceMode.Smart => Strings.KeepParagraphsAndListsDefault,
            WhitespaceMode.LineFaithful => Strings.OneLinePerVisualLine,
            _ => null,
        },
        CarrierScrubMode v => v switch
        {
            CarrierScrubMode.Strip => Strings.CutOutTheRedactedTextDefault,
            CarrierScrubMode.RemoveWhole => Strings.RemoveTheWholeValue,
            CarrierScrubMode.ReportOnly => Strings.LeaveItAndReportIt,
            _ => null,
        },
        RedactionProfile v => v switch
        {
            RedactionProfile.Standard => Strings.StandardDefault,
            RedactionProfile.Maximum => Strings.Maximum,
            _ => null,
        },
        WidthPolicy v => v switch
        {
            WidthPolicy.FixedMarker => Strings.FixedSizeMarkerLineReflows,
            WidthPolicy.CollapsePreserveLayout => Strings.ExactWidthBoxLayoutKept,
            WidthPolicy.OvershootPreserveLayout => Strings.WidenedBoxLayoutKeptDefault,
            WidthPolicy.CloseGap => Strings.CloseTheGapNoBox,
            WidthPolicy.QuantizeGap => Strings.GapRoundedToAWholeEm,
            _ => null,
        },
        PrintScalingMode v => v switch
        {
            PrintScalingMode.ShrinkOversized => Strings.ShrinkOversizedPagesDefault,
            PrintScalingMode.FitToPage => Strings.FitToPage,
            PrintScalingMode.ActualSize => Strings.ActualSize,
            _ => null,
        },
        BatesPosition v => v switch
        {
            BatesPosition.TopLeft => Strings.TopLeft,
            BatesPosition.TopCenter => Strings.TopCentre,
            BatesPosition.TopRight => Strings.TopRight,
            BatesPosition.BottomLeft => Strings.BottomLeft,
            BatesPosition.BottomCenter => Strings.BottomCentre,
            BatesPosition.BottomRight => Strings.BottomRight,
            _ => null,
        },
        _ => null,
    };
}
