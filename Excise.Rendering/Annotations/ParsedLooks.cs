using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using Excise.Core.Content;
using Excise.Core.Document;

namespace Excise.Rendering.Annotations;

/// <summary>
/// What was read from the looks Excise writes for comments, kept from one drawing of a page to the next.
/// Writing a look is quick and reading it back is not. It is found by its content, so a comment that changed
/// is read again.
/// </summary>
internal static class ParsedLooks
{
    private const int MaxLooks = 2000;
    private const int MaxLength = 4096;

    private static readonly ConditionalWeakTable<PdfDocument, ConcurrentDictionary<string, ContentStream>> Kept = new();

    internal static ContentStream Get(PdfDocument document, byte[] content, Func<ContentStream> parse)
    {
        if (content.Length > MaxLength)
            return parse();
        var looks = Kept.GetOrCreateValue(document);
        var key = Encoding.Latin1.GetString(content);
        if (looks.TryGetValue(key, out var kept))
            return kept;
        if (looks.Count >= MaxLooks)
            looks.Clear();
        return looks[key] = parse();
    }
}
