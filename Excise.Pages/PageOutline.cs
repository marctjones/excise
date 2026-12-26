using System.Text.Json;
using Excise.Core.Document;

namespace Excise.Pages;

/// <summary>The document outline, with destinations in the caller's coordinates.</summary>
internal static class PageOutline
{
    internal static Message Answer(PageProgram program)
    {
        var document = program.Document;
        return PageProgram.Ok(json =>
        {
            json.WriteStartArray("outline");
            var count = 0;
            foreach (var (heading, level) in InOrder(PdfOutlineParser.Parse(document), level: 1))
            {
                if (++count > PageProgram.MaxHeadings || json.BytesCommitted + json.BytesPending > PageProgram.MaxListBytes)
                    break;

                json.WriteStartObject();
                json.WriteNumber("level", level);
                var title = heading.Title.Length > PageProgram.MaxTitleLength ? heading.Title[..PageProgram.MaxTitleLength] : heading.Title;
                json.WriteString("title", PageShown.ProperUnicode(title));
                if (heading.PageNumber is { } page)
                    PageShown.WriteDestination(program, json, page, heading.DestinationLeft, heading.DestinationTop);
                json.WriteEndObject();
            }
            json.WriteEndArray();
        });
    }

    private static IEnumerable<(PdfOutlineItem Heading, int Level)> InOrder(IEnumerable<PdfOutlineItem> headings, int level) =>
        headings.SelectMany(heading => InOrder(heading.Children, level + 1).Prepend((heading, level)));
}
