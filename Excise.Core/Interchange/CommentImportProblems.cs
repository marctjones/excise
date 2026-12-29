namespace Excise.Core.Interchange;

/// <summary>What an import of comments could not do, counted, and told to the user in sentences.</summary>
internal sealed class CommentImportProblems
{
    private readonly SortedDictionary<string, int> _leftOut = new(StringComparer.Ordinal);

    internal int MissingPages { get; set; }
    internal int Damaged { get; set; }
    internal int Orphans { get; set; }
    internal int LostStates { get; set; }
    internal int Changed { get; set; }

    /// <param name="kind">What the user calls the kind, in the plural.</param>
    internal void LeftOut(string kind) => _leftOut[kind] = _leftOut.GetValueOrDefault(kind) + 1;

    internal IReadOnlyList<string> Sentences()
    {
        var sentences = new List<string>();
        void Say(int count, string single, string several)
        {
            if (count > 0)
                sentences.Add(count == 1 ? single : $"{count} {several}");
        }
        Say(MissingPages, "A comment is for a page this PDF does not have.", "comments are for pages this PDF does not have.");
        foreach (var (kind, count) in _leftOut)
            sentences.Add($"{(count == 1 ? "1 item" : $"{count} items")} not imported: {kind}.");
        Say(Damaged, "A comment is damaged and was not imported.", "comments are damaged and were not imported.");
        Say(Orphans, "A reply answers a comment that is not there, so it stands alone.", "replies answer comments that are not there, so they stand alone.");
        Say(LostStates, "A review state belongs to a comment that is not there and was not imported.",
            "review states belong to comments that are not there and were not imported.");
        Say(Changed, "A comment in the file differs from the same comment in the PDF. Both are kept.",
            "comments in the file differ from the same comments in the PDF. Both are kept.");
        return sentences;
    }
}
