using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Excise.Core.Document;

namespace Excise.Pages;

/// <summary>The words of one page, with a place for each character.</summary>
internal static class PageWords
{
    internal static Message Answer(PageProgram program, PageQuestion asked, CancellationToken cancellationToken)
    {
        var page = program.Page(asked);
        if (PageShown.Turn(asked) is not { } turn)
            return program.Fail("unsupported");
        var (text, positions) = page.GetShownTextWithPositions(cancellationToken);
        if (positions.Count > PageProgram.MaxCharacters)
            return program.Fail("too-large");

        // EnumerateRunes gives U+FFFD for half of a surrogate pair, which has no place in UTF-8.
        var characters = new StringBuilder(text.Length);
        var places = new byte[positions.Count * 4 * sizeof(float)];
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            characters.Append(rune.ToString());
            if (positions[count] is { } position && PageShown.Shown(page, position, turn) is { } box)
            {
                var place = places.AsSpan(count * 4 * sizeof(float));
                BinaryPrimitives.WriteSingleLittleEndian(place, (float)box.Left);
                BinaryPrimitives.WriteSingleLittleEndian(place[4..], (float)box.Top);
                BinaryPrimitives.WriteSingleLittleEndian(place[8..], (float)box.Right);
                BinaryPrimitives.WriteSingleLittleEndian(place[12..], (float)box.Bottom);
            }
            count++;
        }
        if (count != positions.Count)
            throw new InvalidOperationException($"{count} characters have {positions.Count} positions.");

        return PageProgram.Ok(json => json.WriteString("text", characters.ToString()), places);
    }
}
