using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Excise.App.Services.Printing;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.Rendering;
using Excise.Rendering.Verification;
using SkiaSharp;

namespace Excise.App.Tests.Printing;

/// <summary>
/// The sheets a printer was sent, read by mutool. Only where there is no mutool, as on GitHub's Windows
/// machines, Excise draws them itself; what Windows sends is pictures, so little depends on it.
/// </summary>
internal sealed class PrintedPaper : IDisposable
{
    internal const int Dpi = 144;

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"excise-printed-{Guid.NewGuid():N}.pdf");
    private readonly byte[] _bytes;

    internal PrintedPaper(byte[] bytes)
    {
        _bytes = bytes;
        File.WriteAllBytes(_path, bytes);
        using var document = PdfDocument.Open(bytes);
        SheetCount = document.PageCount;
    }

    internal int SheetCount { get; }

    /// <summary>Null without mutool.</summary>
    internal string? Text
    {
        get
        {
            if (!Mutool.IsAvailable)
                return null;
            var pages = MutoolTextExtractor.ExtractAllPages(_path, SheetCount)
                ?? throw new InvalidOperationException("mutool could not read the printed file.");
            return string.Join('\f', pages);
        }
    }

    /// <summary>The whole file with its streams unpacked, for what is in it but not on a page. Null without mutool.</summary>
    internal string? Unpacked
    {
        get
        {
            if (!Mutool.IsAvailable)
                return null;
            var plain = _path + ".plain";
            try
            {
                VirtualPrinter.RunAsync("mutool", "clean", "-d", _path, plain).GetAwaiter().GetResult();
                return System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(plain));
            }
            finally
            {
                File.Delete(plain);
            }
        }
    }

    internal SKBitmap Draw(int sheet)
    {
        if (Mutool.IsAvailable)
        {
            return MutoolReferenceRenderer.RenderPage(_path, sheet, Dpi)
                ?? throw new InvalidOperationException($"mutool could not draw sheet {sheet}.");
        }
        using var document = PdfDocument.Open(_bytes);
        return new SkiaRenderer().RenderPage(document.GetPage(sheet), new RenderOptions { Dpi = Dpi }, CancellationToken.None);
    }

    /// <summary>
    /// The sheet as it should come out: the page as Excise draws it for paper, where the choices put it.
    /// </summary>
    internal static SKBitmap Expected(PdfDocument document, int page, PrintChoice choice, double margin = PrintPaper.UsualMargin)
    {
        var shape = document.GetPage(page);
        var paper = new PrintableArea(choice.Paper.Width, choice.Paper.Height, margin, margin, margin, margin);
        return PrintSheetPicture.Draw(
            document, page - 1, paper.For(shape.VisualWidth, shape.VisualHeight), choice.Scaling, Dpi, CancellationToken.None);
    }

    /// <summary>
    /// How much of the sheet looks different, from 0 to 1. Two renderers never agree on the edge of a letter,
    /// so tiles of 1/18 inch are compared by their average color. A sheet that lies on its side in the file is
    /// turned first, because printers take their paper upright.
    /// </summary>
    internal static double Difference(SKBitmap expected, SKBitmap printed)
    {
        if (expected.Width > expected.Height == printed.Width > printed.Height)
            return CompareTiles(expected, printed);

        var best = 1.0;
        foreach (var degrees in new[] { 90, 270 })
        {
            using var turned = Turn(printed, degrees);
            best = Math.Min(best, CompareTiles(expected, turned));
        }
        return best;
    }

    public void Dispose() => File.Delete(_path);

    private static double CompareTiles(SKBitmap expected, SKBitmap printed)
    {
        const int pixels = Dpi / 18;
        const int tolerance = 24;
        // A different size of paper is no match, however alike the pages are.
        if (Math.Abs(expected.Width - printed.Width) > 3 || Math.Abs(expected.Height - printed.Height) > 3)
            return 1;

        var (width, height) = (expected.Width / pixels, expected.Height / pixels);
        var (first, second) = (Tiles(expected, width, height), Tiles(printed, width, height));
        var different = 0;
        for (var i = 0; i < first.Length; i++)
        {
            if (Math.Abs(first[i].Red - second[i].Red) > tolerance ||
                Math.Abs(first[i].Green - second[i].Green) > tolerance ||
                Math.Abs(first[i].Blue - second[i].Blue) > tolerance)
                different++;
        }
        return (double)different / first.Length;
    }

    private static SKColor[] Tiles(SKBitmap picture, int width, int height)
    {
        const int pixels = Dpi / 18;
        var colors = picture.Pixels;
        var tiles = new SKColor[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                int red = 0, green = 0, blue = 0, count = 0;
                for (var row = y * pixels; row < Math.Min((y + 1) * pixels, picture.Height); row++)
                {
                    for (var column = x * pixels; column < Math.Min((x + 1) * pixels, picture.Width); column++)
                    {
                        var color = colors[row * picture.Width + column];
                        (red, green, blue, count) = (red + color.Red, green + color.Green, blue + color.Blue, count + 1);
                    }
                }
                if (count > 0)
                    tiles[y * width + x] = new SKColor((byte)(red / count), (byte)(green / count), (byte)(blue / count));
            }
        }
        return tiles;
    }

    private static SKBitmap Turn(SKBitmap picture, int degrees)
    {
        var turned = new SKBitmap(new SKImageInfo(picture.Height, picture.Width, picture.ColorType, picture.AlphaType));
        using var canvas = new SKCanvas(turned);
        canvas.Translate(degrees == 90 ? turned.Width : 0, degrees == 90 ? 0 : turned.Height);
        canvas.RotateDegrees(degrees);
        canvas.DrawBitmap(picture, 0, 0);
        return turned;
    }
}
