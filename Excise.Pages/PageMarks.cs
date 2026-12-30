using System.Globalization;
using System.Text.Json;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Pages;

/// <summary>The marks of one page, those of the file and those that were added.</summary>
internal static class PageMarks
{
    internal static Message Answer(PageProgram program, PageQuestion asked)
    {
        var page = program.Page(asked);
        if (PageShown.Turn(asked) is not { } turn)
            return program.Fail("unsupported");
        var marks = program.File.Marks.On(page.PageNumber - 1)
            .Select(mark => (mark.Name, mark.Annotation, Boxes: Places(page, mark.Annotation, turn)
                .Select(place => PageShown.Shown(page, place, turn)).OfType<PageShown.Box>().Take(PageProgram.MaxLinkBoxes).ToList()))
            .Where(mark => mark.Boxes.Count > 0)
            .Take(PageProgram.MaxMarks)
            .ToList();
        // Only marks in this answer can be named, and a file may list an answer before the mark it is for.
        var names = new Dictionary<PdfDictionary, string>(ReferenceEqualityComparer.Instance);
        foreach (var (name, annotation, _) in marks)
            names[annotation.RawDictionary] = name;
        return PageProgram.Ok(json =>
        {
            json.WriteStartArray("marks");
            foreach (var (name, annotation, boxes) in marks)
            {
                if (json.BytesCommitted + json.BytesPending > PageProgram.MaxListBytes)
                    break;
                var answered = annotation.RawDictionary.ResolveDictionary(program.Document, "IRT") is { } other
                    ? names.GetValueOrDefault(other) : null;
                Write(json, name, annotation, boxes, answered == name ? null : answered);
            }
            json.WriteEndArray();
        });
    }

    private static void Write(Utf8JsonWriter json, string name, PdfAnnotation annotation, List<PageShown.Box> boxes, string? answered)
    {
        json.WriteStartObject();
        json.WriteString("mark", name);
        json.WriteString("kind", Marks.KindOf(annotation));
        if (answered != null)
            json.WriteString("reply-to", answered);
        PageShown.WriteBoxes(json, boxes);
        if (annotation.Color is var (red, green, blue))
            json.WriteString("color", string.Create(CultureInfo.InvariantCulture, $"#{Part(red):x2}{Part(green):x2}{Part(blue):x2}"));
        json.WriteString("text", Text(annotation.Contents ?? ""));
        if (!string.IsNullOrWhiteSpace(annotation.Author))
            json.WriteString("author", Text(annotation.Author));
        if ((annotation.ModDate ?? annotation.CreationDate) is { } when)
            json.WriteString("when", when.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        json.WriteEndObject();
    }

    /// <summary>A note's sign stands upright on the page as it is turned, so its place depends on the turn.</summary>
    private static IEnumerable<PdfRectangle> Places(PdfPage page, PdfAnnotation annotation, int turn) =>
        annotation is { IsTextMarkup: true, QuadPoints: { Count: > 0 } lines } ? lines : [annotation.DisplayBox((page.Rotation + turn) % 360, null)];

    private static int Part(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 255);

    /// <summary>A PDF may end a line with a carriage return.</summary>
    private static string Text(string text) =>
        string.Concat(text.Replace("\r\n", "\n").Replace('\r', '\n').EnumerateRunes().Take(PageProgram.MaxTextLength));
}
