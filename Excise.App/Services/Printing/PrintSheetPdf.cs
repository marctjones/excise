using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.App.Services.Printing;

/// <summary>
/// Lays the drawn pages of a print file (<see cref="Excise.Rendering.Paper.PaperPdf"/>) out on sheets of
/// paper (#2374), so size and position are Excise's and not left to the print system. Nothing is drawn
/// again: each page's own content is placed on its sheet.
/// </summary>
internal static class PrintSheetPdf
{
    private const double PointsPerInch = 72;

    /// <param name="drawnPages">The print file. Its pages are upright and start at 0,0.</param>
    /// <param name="pages">Which pages to print, from 0, in order, each once.</param>
    /// <param name="zoom">The user's own factor on top of <paramref name="scaling"/>.</param>
    internal static void Write(
        byte[] drawnPages, IReadOnlyList<int> pages, PrintableArea paper, PrintScalingMode scaling, double zoom, Stream output,
        CancellationToken cancellationToken)
    {
        using var document = PdfDocument.Open(drawnPages);
        var all = document.Pages;
        var left = pages.Order().ToList();
        var kept = left.ToHashSet();
        for (var i = all.Count - 1; i >= 0; i--)
        {
            if (!kept.Contains(i))
                all.RemoveAt(i);
        }
        for (var i = 0; i < pages.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var at = left.IndexOf(pages[i]);
            if (at != i)
            {
                all.Move(at, i);
                left.RemoveAt(at);
                left.Insert(i, pages[i]);
            }
            PlaceOnSheet(all[i], paper, scaling, zoom);
        }
        document.Save(output, encryptionOptions: null);
    }

    private static void PlaceOnSheet(PdfPage page, PrintableArea paper, PrintScalingMode scaling, double zoom)
    {
        double width = page.VisualWidth, height = page.VisualHeight;
        var sheet = paper.For(width, height);
        var place = PrintPageLayout.Place(width, height, sheet, scaling, zoom: zoom);
        var bottom = sheet.PaperHeight - place.Y - place.Height;

        var start =
            $"q\n{PdfNumberFormatter.Format(place.Scale)} 0 0 {PdfNumberFormatter.Format(place.Scale)} {PdfNumberFormatter.Format(place.X * PointsPerInch)} {PdfNumberFormatter.Format(bottom * PointsPerInch)} cm\n0 0 {PdfNumberFormatter.Format(width)} {PdfNumberFormatter.Format(height)} re W n\n";
        page.SetContentStreamBytes([.. Encoding.ASCII.GetBytes(start), .. page.GetContentStreamBytes(), .. "\nQ\n"u8]);
        page.Dictionary["MediaBox"] = PdfArray.FromRectangle(0, 0, sheet.PaperWidth * PointsPerInch, sheet.PaperHeight * PointsPerInch);
    }
}
