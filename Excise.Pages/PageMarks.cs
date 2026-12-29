using System.Globalization;
using System.Text.Json;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Pages;

/// <summary>The marks of one page, those of the file and those that were added.</summary>
internal static class PageMarks
{
    internal static Message Answer(PageProgram program, PageQuestion asked)
    {
        var page = program.Page(asked);
        return PageProgram.Ok(json =>
        {
            json.WriteStartArray("marks");
            var count = 0;
            foreach (var (name, annotation) in program.File.Marks.On(page.PageNumber - 1))
            {
                var boxes = Places(page, annotation).Select(place => PageShown.Shown(page, place)).OfType<PageShown.Box>()
                    .Take(PageProgram.MaxLinkBoxes).ToList();
                if (boxes.Count == 0)
                    continue;
                if (++count > PageProgram.MaxMarks || json.BytesCommitted + json.BytesPending > PageProgram.MaxListBytes)
                    break;
                Write(json, name, annotation, boxes);
            }
            json.WriteEndArray();
        });
    }

    private static void Write(Utf8JsonWriter json, string name, PdfAnnotation annotation, List<PageShown.Box> boxes)
    {
        json.WriteStartObject();
        json.WriteString("mark", name);
        json.WriteString("kind", Marks.KindOf(annotation));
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

    private static IEnumerable<PdfRectangle> Places(PdfPage page, PdfAnnotation annotation) =>
        annotation is { IsTextMarkup: true, QuadPoints: { Count: > 0 } lines } ? lines : [annotation.DisplayBox(page.Rotation, null)];

    private static int Part(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 255);

    /// <summary>A PDF may end a line with a carriage return.</summary>
    private static string Text(string text) =>
        string.Concat(text.Replace("\r\n", "\n").Replace('\r', '\n').EnumerateRunes().Take(PageProgram.MaxTextLength));
}
