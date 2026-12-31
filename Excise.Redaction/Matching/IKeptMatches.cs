using Excise.Content.Text;
using Excise.Core.Document;

namespace Excise.Redaction.Matching;

/// <summary>
/// The matches a reviewer kept (#2567), as the redaction of one term asks about them. A term redaction knows
/// no more of a review than this; <see cref="ReviewedRedaction"/> runs one for each reviewed term.
/// </summary>
internal interface IKeptMatches
{
    /// <summary>Whether the reviewer kept this match.</summary>
    bool Keeps(int pageNumber, IReadOnlyList<Letter> match, InteractiveOwners owners);

    /// <summary>The page changed: find the kept matches again.</summary>
    /// <param name="page">The page.</param>
    /// <param name="removed">The letters the change was to remove.</param>
    void Follow(PdfPage page, IReadOnlyCollection<Letter> removed);
}
