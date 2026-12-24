using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Excise.App.Services.Printing;

/// <summary>A paper size, upright, in inches. <paramref name="Name"/> is also what CUPS calls it.</summary>
internal sealed record PrintPaper(string Name, double Width, double Height)
{
    private const double MillimetresPerInch = 25.4;

    /// <summary>The edge most printers cannot print on, for when the printer has not said.</summary>
    internal const double UsualMargin = 0.25;

    internal static readonly PrintPaper Letter = new("Letter", 8.5, 11);
    internal static readonly PrintPaper A4 = FromMillimetres("A4", 210, 297);

    internal static IReadOnlyList<PrintPaper> All { get; } =
    [
        Letter,
        new("Legal", 8.5, 14),
        new("Tabloid", 11, 17),
        A4,
        FromMillimetres("A3", 297, 420),
        FromMillimetres("A5", 148, 210),
    ];

    /// <summary>What a printer here most likely holds.</summary>
    internal static PrintPaper ForRegion(string region) =>
        region is "US" or "CA" or "MX" or "PH" or "CL" or "CO" or "VE" or "PR" ? Letter : A4;

    internal static PrintPaper Usual => ForRegion(RegionInfo.CurrentRegion.TwoLetterISORegionName);

    public double WidthMillimetres => Width * MillimetresPerInch;

    public double HeightMillimetres => Height * MillimetresPerInch;

    public PrintableArea Area => new(Width, Height, UsualMargin, UsualMargin, UsualMargin, UsualMargin);

    /// <summary>What the list shows, in the units its paper is sold in.</summary>
    public override string ToString() =>
        Name.StartsWith('A')
            ? string.Create(CultureInfo.CurrentCulture, $"{Name} ({WidthMillimetres:0} × {HeightMillimetres:0} mm)")
            : string.Create(CultureInfo.CurrentCulture, $"{Name} ({Width:0.#} × {Height:0.#} in)");

    private static PrintPaper FromMillimetres(string name, double width, double height) =>
        new(name, width / MillimetresPerInch, height / MillimetresPerInch);
}

/// <summary>An upright sheet and the edges the printer leaves blank, in inches.</summary>
internal readonly record struct PrintableArea(
    double Width, double Height, double Left, double Top, double Right, double Bottom)
{
    /// <summary>The sheet the way a page of this shape prints best: turned when the shapes are opposite.</summary>
    internal PrintDeviceGeometry For(double pageWidth, double pageHeight, double dpi = PrintPageLayout.MaxDeviceDpi) =>
        PrintPageLayout.ChooseLandscape(pageWidth, pageHeight, Width, Height) == true
            ? new(Height, Width, Top, Right, Height - Top - Bottom, Width - Left - Right, dpi, dpi)
            : new(Width, Height, Left, Top, Width - Left - Right, Height - Top - Bottom, dpi, dpi);
}
