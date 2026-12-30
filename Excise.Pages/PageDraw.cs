using System.Text.Json;
using SkiaSharp;
using Excise.Core.Document;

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
        return PageProgram.Ok(json => WriteMissingFonts(json, missingFonts), pixels);
    }

    /// <summary>The fonts whose text is not drawn, for want of a font that has it. Left out when there are none.</summary>
    private static void WriteMissingFonts(Utf8JsonWriter json, IEnumerable<string> names)
    {
        var told = names
            .Select(name => string.Concat(name.EnumerateRunes().Take(PageProgram.MaxFontNameLength)))
            .Distinct().Order(StringComparer.Ordinal).Take(PageProgram.MaxMissingFonts).ToList();
        if (told.Count == 0)
            return;
        json.WriteStartArray("missing-fonts");
        foreach (var name in told)
            json.WriteStringValue(name);
        json.WriteEndArray();
    }
}
