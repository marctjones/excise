using Excise.Objects.Localization;

namespace Excise.Interchange;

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
        void Say(int count, string otherName)
        {
            if (count > 0)
                sentences.Add(MessageText.Plural(Messages.ResourceManager, otherName, count));
        }
        Say(MissingPages, nameof(Messages.CommentsForMissingPages_Other));
        foreach (var (kind, count) in _leftOut)
            sentences.Add(MessageText.Plural(Messages.ResourceManager, nameof(Messages.ItemsNotImported_Other), count, kind));
        Say(Damaged, nameof(Messages.CommentsDamaged_Other));
        Say(Orphans, nameof(Messages.RepliesWithoutComment_Other));
        Say(LostStates, nameof(Messages.ReviewStatesWithoutComment_Other));
        Say(Changed, nameof(Messages.CommentsDifferFromPdf_Other));
        return sentences;
    }
}
