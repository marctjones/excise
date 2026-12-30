using System.Text.Json;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Pages;

/// <summary>
/// Places as Rackmac counts them: points from the top left of the page as it shows, after an extra turn.
/// </summary>
internal static class PageShown
{
    internal readonly record struct Box(double Left, double Top, double Right, double Bottom);

    /// <summary>A place in the page's own space as the caller counts it. Null when its numbers are no place.</summary>
    internal static Box? Shown(PdfPage page, PdfRectangle place, int turn = 0)
    {
        if (!double.IsFinite(place.Left + place.Bottom + place.Right + place.Top))
            return null;

        var shown = PdfCoordinateMapper.ToVisualPoints(page, PdfPageRect.FromContentPoints(page.PageNumber, place));
        var box = new Box(shown.X * page.UserUnit, shown.Y * page.UserUnit, shown.Right * page.UserUnit, shown.Y2 * page.UserUnit);
        box = TurnBox(box, turn, page.VisualWidth * page.UserUnit, page.VisualHeight * page.UserUnit);
        return Math.Min(box.Left, box.Top) > -PageProgram.MaxNumber && Math.Max(box.Right, box.Bottom) < PageProgram.MaxNumber ? box : null;
    }

    /// <summary>A place as the caller counts it, in the page's own space: the other way round from <see cref="Shown"/>, without a turn.</summary>
    internal static PdfRectangle InPage(PdfPage page, Box box)
    {
        var shown = PdfPageRect.VisualPoints(page.PageNumber, box.Left / page.UserUnit, box.Top / page.UserUnit,
            (box.Right - box.Left) / page.UserUnit, (box.Bottom - box.Top) / page.UserUnit);
        return PdfCoordinateMapper.ToContentPoints(page, shown).ToPdfRectangle();
    }

    internal static void WriteBoxes(Utf8JsonWriter json, IEnumerable<Box> boxes)
    {
        json.WriteStartArray("boxes");
        foreach (var box in boxes)
        {
            json.WriteStartArray();
            json.WriteNumberValue(box.Left);
            json.WriteNumberValue(box.Top);
            json.WriteNumberValue(box.Right);
            json.WriteNumberValue(box.Bottom);
            json.WriteEndArray();
        }
        json.WriteEndArray();
    }

    /// <summary>A box on the page as the file shows it, moved onto the page after an extra clockwise turn.</summary>
    internal static Box TurnBox(Box box, int turn, double width, double height) => turn switch
    {
        90 => new Box(height - box.Bottom, box.Left, height - box.Top, box.Right),
        180 => new Box(width - box.Right, height - box.Bottom, width - box.Left, height - box.Top),
        270 => new Box(box.Top, width - box.Right, box.Bottom, width - box.Left),
        _ => box,
    };

    /// <summary>The extra turn, or null when the question asks for one the messages do not have.</summary>
    internal static int? Turn(PageQuestion asked)
    {
        if (!asked.Has("turn"))
            return 0;
        return asked.WholeNumberOrNull("turn") is 0 or 90 or 180 or 270 ? asked.WholeNumber("turn") : null;
    }

    internal static string ProperUnicode(string text) => string.Concat(text.EnumerateRunes());

    internal static void WriteDestination(PageProgram program, Utf8JsonWriter json, int pageNumber, double? left, double? top)
    {
        json.WriteNumber("page", pageNumber - 1);
        if (left == null && top == null)
            return;

        // On a page turned by a quarter, how far down is the destination's x, and on any other its y.
        var page = program.Document.GetPage(pageNumber);
        if ((page.Rotation is 90 or 270 ? left : top) == null)
            return;
        var (x, y) = (left ?? page.EffectiveCropBox.Left, top ?? page.EffectiveCropBox.Top);
        if (Shown(page, new PdfRectangle(x, y, x, y)) is { } place)
            json.WriteNumber("top", place.Top);
    }
}
