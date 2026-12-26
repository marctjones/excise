using System.Text.Json;
using Excise.Core.Document;

namespace Excise.Pages;

/// <summary>The links of one page, in the caller's coordinates.</summary>
internal static class PageLinks
{
    internal static Message Answer(PageProgram program, PageQuestion asked)
    {
        var page = program.Page(asked);
        if (PageShown.Turn(asked) is not { } turn)
            return program.Fail("unsupported");
        return PageProgram.Ok(json =>
        {
            json.WriteStartArray("links");
            var count = 0;
            foreach (var link in page.GetLinks())
            {
                var boxes = link.Boxes.Select(box => PageShown.Shown(page, box, turn)).OfType<PageShown.Box>().Take(PageProgram.MaxLinkBoxes).ToList();
                if (boxes.Count == 0)
                    continue;
                if (++count > PageProgram.MaxLinks || json.BytesCommitted + json.BytesPending > PageProgram.MaxListBytes)
                    break;

                json.WriteStartObject();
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
                if (link.Kind == PdfLinkKind.InternalDestination)
                    PageShown.WriteDestination(program, json, link.DestinationPage, link.DestinationLeft, link.DestinationTop);
                else if (link.Address is { Length: <= PageProgram.MaxAddressLength } address)
                    json.WriteString("address", PageShown.ProperUnicode(address));
                json.WriteEndObject();
            }
            json.WriteEndArray();
        });
    }
}
