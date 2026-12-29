using SkiaSharp;

namespace Excise.Pages;

/// <summary>Draws a rectangle of one page.</summary>
internal static class PageDraw
{
    internal static Message Answer(PageProgram program, PageQuestion asked, CancellationToken cancellationToken)
    {
        var page = program.Page(asked);
        if (PageShown.Turn(asked) is not { } turn)
            return program.Fail("unsupported");
        var scale = asked.Number("scale");
        int x = asked.WholeNumber("x"), y = asked.WholeNumber("y");
        int width = asked.WholeNumber("width"), height = asked.WholeNumber("height");
        if (scale <= 0 || width <= 0 || height <= 0)
            throw new InvalidDataException("There is nothing to draw.");
        if ((long)width * height > PageProgram.MaxDrawnPixels || (long)x + width > int.MaxValue || (long)y + height > int.MaxValue)
            return program.Fail("too-large");

        var missingFonts = new HashSet<string>();
        var pixels = program.Drawn.Draw(page, scale * page.UserUnit, SKRectI.Create(x, y, width, height), cancellationToken, turn, missingFonts);
        program.LogMissingFonts(missingFonts);
        return new Message("{}"u8.ToArray(), pixels);
    }
}
