using Excise.Core.Primitives;

namespace Excise.Core.Content;

/// <summary>
/// How much a page may cost by drawing the same forms again. Forms that each draw the next ten times multiply
/// at every level: eleven of them, 3.5 KB in a file, ask for a hundred billion runs. The first run of a form is
/// never counted, so an ordinary page can't come near the limit by its size, only by repetition.
/// </summary>
internal sealed class FormRunBudget
{
    /// <summary>In bytes of content; about a second of reading, or some seconds of drawing.</summary>
    internal const long MaxRepeatedCost = 100_000_000;

    /// <summary>What a run costs besides its content, also in bytes.</summary>
    private const int CostOfARun = 100;

    private readonly HashSet<PdfStream> _drawn = new(ReferenceEqualityComparer.Instance);
    private long _repeatedCost;

    /// <summary>Whether <paramref name="form"/> may run now. Once the answer was no, only new forms may.</summary>
    internal bool TryRun(PdfStream form, int contentLength)
    {
        if (_drawn.Add(form))
            return true;
        if (_repeatedCost > MaxRepeatedCost)
            return false;
        _repeatedCost += CostOfARun + contentLength;
        return true;
    }
}
