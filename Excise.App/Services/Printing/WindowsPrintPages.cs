using System;
using System.Collections.Generic;
using System.Threading;
using Excise.Core.Document;
using SkiaSharp;

namespace Excise.App.Services.Printing;

/// <summary>
/// The sheets behind the Windows print dialog (#2374), without anything of Windows in it: which pages
/// there are for the paper and pages chosen, and how each looks. Windows may ask from several threads.
/// </summary>
internal sealed class WindowsPrintPages
{
    private readonly PdfDocument _document;
    private readonly PrintScalingMode _scaling;
    private readonly Lock _lock = new();
    private IReadOnlyList<int> _sheets = [];
    private PrintDeviceGeometry _paper;

    internal WindowsPrintPages(PdfDocument document, PrintScalingMode scaling)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _scaling = scaling;
        StartsWide = IsWide(0);
    }

    /// <summary>The dialog starts with the paper turned for the first page.</summary>
    internal bool StartsWide { get; }

    /// <summary>
    /// Take the dialog's choices. Returns how many sheets there are, 0 when the chosen pages are not in the
    /// document.
    /// </summary>
    internal int Choose(PrintDeviceGeometry paper, IReadOnlyList<PrintPageRange> ranges)
    {
        lock (_lock)
        {
            _paper = paper;
            _sheets = PrintPageSequence.Build(_document.PageCount, ranges, 1, collate: true);
            return _sheets.Count;
        }
    }

    /// <summary>The sheet as it will print, <paramref name="width"/> pixels wide.</summary>
    internal SKBitmap Preview(int number, int width, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            var page = _sheets[number - 1];
            var turned = IsTurned(page);
            var picture = PrintSheetPicture.Draw(
                _document, page, turned ? Turn(_paper) : _paper, _scaling, width / _paper.PaperWidth, cancellationToken);
            if (!turned)
                return picture;

            using (picture)
            {
                var upright = new SKBitmap(new SKImageInfo(picture.Height, picture.Width, picture.ColorType, picture.AlphaType));
                using var canvas = new SKCanvas(upright);
                canvas.Translate(upright.Width, 0);
                canvas.RotateDegrees(90);
                canvas.DrawBitmap(picture, 0, 0);
                return upright;
            }
        }
    }

    /// <summary>The sheet at the printer's resolution. The caller disposes its picture.</summary>
    internal PrintSheetRaster Render(int number, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            var turned = IsTurned(_sheets[number - 1]);
            var raster = new PrintSheetSource(_document, _sheets, _scaling)
                .Render(number - 1, turned ? Turn(_paper) : _paper, cancellationToken);
            raster.Turned = turned;
            return raster;
        }
    }

    /// <summary>
    /// A page shaped unlike the first is turned to fit. The others follow the orientation in the dialog,
    /// which the user may have changed.
    /// </summary>
    private bool IsTurned(int page) => IsWide(page) != StartsWide;

    private bool IsWide(int page)
    {
        var shape = _document.GetPage(page + 1);
        return shape.VisualWidth > shape.VisualHeight;
    }

    /// <summary>The sheet turned a quarter left, so its top edge is the edge of the paper that was on the right.</summary>
    private static PrintDeviceGeometry Turn(PrintDeviceGeometry paper) => new(
        paper.PaperHeight, paper.PaperWidth,
        paper.PrintableY, paper.PaperWidth - paper.PrintableX - paper.PrintableWidth,
        paper.PrintableHeight, paper.PrintableWidth,
        paper.DpiY, paper.DpiX);
}
