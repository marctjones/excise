using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Excise.Core.Fonts;

namespace Excise.Core.Redaction.Recovery;

/// <summary>
/// #1589 — what could fit a redaction mark: how many characters, which pattern
/// classes, which dictionary words, and how many bits of uncertainty are left.
///
/// <para><b>This is measurement, not recovery.</b> Nothing here reads a removed
/// character. It states a CONSTRAINT the removed text must satisfy, and the
/// size of the set that satisfies it. Even at one surviving candidate the
/// output is "one candidate fits, 0 bits remain", never "the answer is X" —
/// the epistemic difference between a constraint and a claim is the whole
/// safety property (#1131/#1126), and it is why this returns a
/// <see cref="RecoveryConfidence.Candidate"/> finding and not a certain one.</para>
///
/// <para><b>Why bits are the security number.</b> A candidate list is only as
/// interesting as it is short. "14 of 90,000 surnames fit" is a statement about
/// how much the redaction leaked, and it stays true whether or not a reader
/// finds the right one in the list. Context ranking reorders the list; it never
/// changes membership, so the bit count is a property of the width bound alone
/// and is reproducible.</para>
/// </summary>
public static class RedactionFitAnalyzer
{
    /// <summary>How far a word's width may be from the gap's, in points.</summary>
    internal const double DefaultTolerancePt = 0.5;

    /// <summary>
    /// Pattern classes worth naming, in the order a reader cares about. Each is
    /// a fixed-shape string whose width can be measured directly, so "does an
    /// SSN fit" is answered by measurement rather than by a character count.
    /// </summary>
    private static readonly (string Name, string Sample)[] FixedFormats =
    {
        ("US SSN (ddd-dd-dddd)", "000-00-0000"),
        ("US phone ((ddd) ddd-dddd)", "(000) 000-0000"),
        ("date (dd/dd/dddd)", "00/00/0000"),
        ("date (dddd-dd-dd)", "0000-00-00"),
        ("currency amount ($d,ddd.dd)", "$0,000.00"),
    };

    public sealed record FitReport
    {
        public required double WidthPt { get; init; }
        public required string Font { get; init; }
        public required double FontSizePt { get; init; }
        /// <summary>Using the font's WIDEST glyph — fewest that can fill the span.</summary>
        public required int MinCharacters { get; init; }
        /// <summary>Using the font's NARROWEST glyph — most that can fit.</summary>
        public required int MaxCharacters { get; init; }
        public required IReadOnlyList<string> PatternClasses { get; init; }
        public required IReadOnlyList<Candidate> Candidates { get; init; }
        public required int CandidatesConsidered { get; init; }
        /// <summary>What the gap gives away: log2 of the words tested over the words that fit. 0 when none fits.</summary>
        public required double BitsLeaked { get; init; }
        /// <summary>"fits exactly" | "narrowed" | "wide open".</summary>
        public required string Confidence { get; init; }
        public string? MetricNote { get; init; }
        /// <summary>Where the budget came from — see <see cref="WidthBudget"/>.</summary>
        public string WidthBasis { get; init; } = "mark width";

        /// <summary>How many words fit. <see cref="Candidates"/> holds only the best of them.</summary>
        public int CandidatesFit { get; init; }

        /// <summary>
        /// Words that could not be tested, because the font in the file no longer has one of their letters. They are
        /// neither fitting nor unfit.
        /// </summary>
        public int CandidatesNotMeasured { get; init; }

        /// <summary>The letters behind <see cref="CandidatesNotMeasured"/>, in order.</summary>
        public string MissingLetters { get; init; } = "";

        /// <summary>All words of the caller's own list that fit, also those that <see cref="Candidates"/> has no room for.</summary>
        internal IReadOnlyList<string> ListedWordsThatFit { get; init; } = [];

        internal FitReport() { }
    }

    /// <summary>
    /// The admissible interval for the removed text's rendered width:
    /// <c>[UpperPt - PaddingPt, UpperPt]</c>.
    ///
    /// <para><b>Why an interval and not a number.</b> Two independent
    /// measurements bound the same quantity and neither is exact. A redaction
    /// BOX is drawn around the run with some padding, so it is an upper bound.
    /// The GAP between the surviving glyphs on either side — the neighbour-shift
    /// channel (Bland et al., PETS 2023) — is also an upper bound, loose by the
    /// word spaces the removed run sat between. Intersecting the two is strictly
    /// tighter than either, and it is the one place where excise's exact
    /// content-stream positions beat a pixel measurement outright.</para>
    ///
    /// <para>The intersection can come out EMPTY, and that is a finding, not an
    /// error: the box and the surviving glyphs disagree about how much room the
    /// removed text had. Falling back to the box alone and saying so is the
    /// honest move — narrowing to an interval derived from a contradiction
    /// would silently drop the right answer.</para>
    /// </summary>
    public readonly record struct WidthBudget(double UpperPt, double PaddingPt, string Basis)
    {
        public double LowerPt => Math.Max(0, UpperPt - PaddingPt);

        /// <summary>
        /// The only widths the text can have had, where the letters on both sides and the line's word space are known:
        /// the gap, or the gap less one or two word spaces. Null when any width between the bounds will do.
        /// </summary>
        internal IReadOnlyList<double>? Exact { get; init; }

        /// <summary>How much wider than the box the text may have been, because a redaction takes out letters the box only touches.</summary>
        internal double OvershootPt { get; init; }

        /// <summary>
        /// The budget of a gap whose word space was measured on the line. <paramref name="mark"/> is the box over it:
        /// it says how many of the word spaces went with the text. A box may be drawn wider than the gap, and a little
        /// narrower than the text, because a redaction takes out letters that the box only touches.
        /// </summary>
        internal static WidthBudget FromMeasuredGap(double gapPt, double spacePt, int openSides, WidthBudget mark, double emPt)
        {
            var widths = Enumerable.Range(0, openSides + 1)
                .Select(spaces => gapPt - spaces * spacePt)
                .Where(width => width > 0 && width <= mark.UpperPt + emPt * 0.2)
                .ToList();
            if (widths.Count == 0) return mark with { Basis = "mark width (neighbour gap disagrees)" };
            return new WidthBudget(widths[0], widths[0] - widths[^1], "mark width ∩ neighbour gap") { Exact = widths };
        }

        /// <summary>
        /// How far a width is from fitting, in points: positive for too wide. Null when it is further than
        /// <paramref name="tolerancePt"/>.
        /// </summary>
        internal double? ErrorOf(double widthPt, double tolerancePt)
        {
            if (Exact is { } widths)
            {
                var nearest = double.MaxValue;
                foreach (var width in widths)
                    if (Math.Abs(widthPt - width) < Math.Abs(nearest)) nearest = widthPt - width;
                return Math.Abs(nearest) <= tolerancePt ? nearest : null;
            }
            // Narrower than the budget by up to the padding allowance is fine; WIDER than it by more than the
            // tolerance is not, apart from the sliver by which a box can miss the ends of its text.
            var error = widthPt - UpperPt;
            return error <= Math.Max(tolerancePt, OvershootPt) && error >= -(PaddingPt + tolerancePt) ? error : null;
        }

        /// <summary>The box width with a producer-padding allowance.</summary>
        public static WidthBudget FromMark(double markWidthPt, double fontSizePt) =>
            new(markWidthPt, fontSizePt * 0.5, "mark width");

        /// <summary>
        /// The glyph-to-glyph gap between the surviving neighbours. The removed
        /// run cannot have been wider than the gap; how much NARROWER it could
        /// be depends on what bounds the gap.
        ///
        /// <para><paramref name="openSides"/> is how many of the two sides end
        /// at a glyph that is NOT whitespace. Each of those could have had a
        /// word space between it and the removed run, so each costs one space
        /// advance of slack. A side bounded by a surviving SPACE costs nothing:
        /// the space is still there, so the removed text started exactly where
        /// it ends. That distinction is the whole value of this channel — on a
        /// redaction that deletes the word and leaves the spaces around it, both
        /// sides are closed and the gap is an EQUALITY, not a bound.</para>
        /// </summary>
        public static WidthBudget FromNeighbourGap(double gapPt, double spaceAdvancePt, int openSides) =>
            new(gapPt, Math.Max(0, spaceAdvancePt) * Math.Clamp(openSides, 0, 2), "neighbour gap");

        /// <summary>
        /// The tighter of two bounds on the same span, or the first one with a
        /// note when they genuinely contradict each other.
        /// </summary>
        /// <param name="epsilonPt">
        /// How far the two may cross before it counts as a contradiction. This
        /// is not slop for its own sake: the box comes from a content-stream
        /// <c>re</c> and the gap from accumulated glyph advances, so the two
        /// describe the same edge through different arithmetic and land a
        /// hundredth of a point apart routinely. Without this, the commonest
        /// case in the corpus — a box drawn flush to the removed run, both
        /// bounds agreeing to 0.04pt — reported as a DISAGREEMENT and fell back
        /// to the loose box bound, i.e. the tightest available measurement was
        /// discarded precisely when it was right.
        /// </param>
        public static WidthBudget Intersect(WidthBudget box, WidthBudget gap, double epsilonPt = 0.5)
        {
            var upper = Math.Min(box.UpperPt, gap.UpperPt);
            var lower = Math.Max(box.LowerPt, gap.LowerPt);
            if (upper <= 0 || lower - upper > epsilonPt)
                return box with { Basis = "mark width (neighbour gap disagrees)" };

            // Crossed by less than epsilon: the two agree on a point, and the
            // interval collapses onto it rather than inverting.
            if (lower > upper) return new WidthBudget(upper, 0, "mark width ∩ neighbour gap");

            return new WidthBudget(upper, upper - lower, "mark width ∩ neighbour gap");
        }
    }

    /// <summary>
    /// The font's word-space advance in points, or 0 when it has no metric for
    /// one. Exposed because the neighbour gap is only interpretable with it.
    /// </summary>
    public static double SpaceAdvancePt(string baseFont, double fontSizePt)
    {
        var w = MeasureWidth(" ", baseFont, fontSizePt);
        return w < 0 ? 0 : w;
    }

    /// <summary>Analyse one mark against a <see cref="WidthBudget"/>.</summary>
    public static FitReport Analyse(
        WidthBudget budget,
        string baseFont,
        double fontSizePt,
        IReadOnlyList<string>? dictionary = null,
        double tolerancePt = DefaultTolerancePt,
        int maxCandidates = 50)
    {
        if (FontRuler.Standard(baseFont) is not { } ruler)
            // No metrics for this font: the width is still a real measurement,
            // but nothing can be said about how many characters fill it. Saying
            // so beats inventing a range from a default font.
            return Empty(budget.UpperPt, baseFont, fontSizePt,
                $"no standard metrics for /{baseFont}; character range not derivable") with { WidthBasis = budget.Basis };
        return Analyse(budget, new LineMeasure(ruler, fontSizePt), new WordMeasures(ruler, Listed(dictionary)), tolerancePt, maxCandidates);
    }

    private static IEnumerable<CandidateWord> Listed(IReadOnlyList<string>? words) =>
        (words ?? []).Select(word => new CandidateWord(word, IsName: false, [], 0, 0));

    /// <summary>One line's font, the points an em takes on it, and its spacing.</summary>
    /// <param name="LetterSpacingPt">What the line adds after each letter.</param>
    /// <param name="WordSpacePt">From the end of one word to the start of the next, or null for the font's own blank.</param>
    internal readonly record struct LineMeasure(FontRuler Ruler, double EmPt, double LetterSpacingPt = 0, double? WordSpacePt = null)
    {
        public double SpacePt => WordSpacePt ?? (Ruler.WidthOf(' ') ?? 0) / 1000 * EmPt + LetterSpacingPt;

        public double WidthPt(FontRuler.Measured word) =>
            word.Units / 1000 * EmPt + word.Letters * LetterSpacingPt + word.Blanks * SpacePt;

        /// <summary>The width of a text, or null when the font has no width for one of its letters.</summary>
        public double? WidthPt(string text) => Ruler.Measure(text) is { Missing: null } word ? WidthPt(word) : null;
    }

    /// <summary>A word list measured once in one font, for all the marks on lines set in it.</summary>
    internal sealed class WordMeasures
    {
        public WordMeasures(FontRuler ruler, IEnumerable<CandidateWord> words)
        {
            var missing = new SortedSet<char>();
            foreach (var word in words)
            {
                Count++;
                var measured = ruler.Measure(word.Text);
                if (measured.Missing is { } letter) { NotMeasured++; missing.Add(letter); }
                else Words.Add((word, measured));
            }
            MissingLetters = string.Concat(missing);
        }

        public List<(CandidateWord Word, FontRuler.Measured Measured)> Words { get; } = [];
        public int Count { get; }
        public int NotMeasured { get; }
        public string MissingLetters { get; }
    }

    /// <param name="ErrorPt">Rendered width minus the budget. Negative = narrower than the gap.</param>
    public readonly record struct Candidate(string Text, double WidthPt, double ErrorPt)
    {
        /// <summary>Where the word was found. Null for a word of the caller's own list.</summary>
        public CandidateWord? Word { get; init; }
    }

    /// <summary>
    /// Analyse one mark's width budget.
    /// </summary>
    /// <param name="widthPt">The span the removed text occupied.</param>
    /// <param name="baseFont">/BaseFont name; metrics are keyed by it, not the resource name.</param>
    /// <param name="dictionary">Candidate words. Empty is fine — the length and pattern analysis stands alone.</param>
    /// <param name="tolerancePt">How close a candidate's rendered width must be.</param>
    /// <param name="maxCandidates">Bound on the returned list; the COUNT is still reported in full.</param>
    /// <param name="paddingPt">
    /// How much of <paramref name="widthPt"/> may be BOX PADDING rather than
    /// text. A redaction box is drawn around the run it covers, not flush to
    /// the glyphs, so a mark's width is an UPPER bound on the removed text's
    /// width and a candidate is admissible when it is up to this much narrower.
    /// Zero for a true glyph-to-glyph gap, where the budget is an equality.
    /// Getting this wrong in the strict direction is not a safe default: it
    /// silently rejects the right answer, which reads as "nothing fits" and
    /// understates the leak.
    /// </param>
    public static FitReport Analyse(
        double widthPt,
        string baseFont,
        double fontSizePt,
        IReadOnlyList<string>? dictionary = null,
        double tolerancePt = DefaultTolerancePt,
        int maxCandidates = 50,
        double paddingPt = 0) =>
        Analyse(new WidthBudget(widthPt, paddingPt, "mark width"), baseFont, fontSizePt, dictionary, tolerancePt, maxCandidates);

    /// <summary>What fits <paramref name="budget"/> on a line that is measured by its own font.</summary>
    internal static FitReport Analyse(
        WidthBudget budget, LineMeasure line, WordMeasures words, double tolerancePt = DefaultTolerancePt, int maxCandidates = 50)
    {
        var baseFont = line.Ruler.BaseFont;
        if (budget.UpperPt <= 0 || line.EmPt <= 0)
            return Empty(budget.UpperPt, baseFont, line.EmPt, "degenerate width or font size");
        if (line.Ruler.Extremes() is not { } extremes)
            return Empty(budget.UpperPt, baseFont, line.EmPt, $"/{baseFont} has no letter widths; character range not derivable");

        // The character range uses the FULL width as its upper bound and the
        // padding-adjusted width as its lower one.
        var minChars = Math.Max(1, (int)Math.Floor(budget.LowerPt / Math.Max(0.01, extremes.Widest / 1000 * line.EmPt + line.LetterSpacingPt)));
        var maxChars = Math.Max(minChars, (int)Math.Ceiling(budget.UpperPt / Math.Max(0.01, extremes.Narrowest / 1000 * line.EmPt + line.LetterSpacingPt)));

        var candidates = new List<Candidate>();
        foreach (var (word, measured) in words.Words)
        {
            var width = line.WidthPt(measured);
            if (budget.ErrorOf(width, tolerancePt) is { } error)
                candidates.Add(new Candidate(word.Text, Math.Round(width, 2), Math.Round(error, 2)) { Word = word });
        }

        // How far the gap narrows the list. With no list there is nothing to narrow, so the character range carries the
        // statement instead and the bit count is 0 with the note saying why.
        var fitCount = candidates.Count;
        var bits = fitCount > 0 ? Math.Log2((double)words.Words.Count / fitCount) : 0;

        return new FitReport
        {
            WidthPt = Math.Round(budget.UpperPt, 2),
            Font = baseFont,
            FontSizePt = Math.Round(line.EmPt, 2),
            MinCharacters = minChars,
            MaxCharacters = maxChars,
            PatternClasses = FittingPatternClasses(budget, line, tolerancePt),
            Candidates = Ranked(candidates, budget).Take(maxCandidates).ToList(),
            CandidatesFit = fitCount,
            CandidatesConsidered = words.Count,
            ListedWordsThatFit = candidates.Where(c => c.Word!.Sources.Contains(CandidateWords.CallersList)).Select(c => c.Text).ToList(),
            CandidatesNotMeasured = words.NotMeasured,
            MissingLetters = words.MissingLetters,
            BitsLeaked = Math.Round(bits, 2),
            Confidence = DescribeConfidence(fitCount, words.Count),
            MetricNote = words.Count == 0 ? "no dictionary supplied; bits reflect the pattern analysis only" : null,
            WidthBasis = budget.Basis,
        };
    }

    /// <summary>
    /// Best first. Where the gap states the width, how closely a word fits comes first, in steps: less than a tenth of a
    /// point is rounding. Between words that fit alike, one that stands in more files comes first, then a name, then the
    /// commoner one.
    /// </summary>
    private static IEnumerable<Candidate> Ranked(List<Candidate> candidates, WidthBudget budget) =>
        candidates
            .OrderBy(c => budget.Exact == null && budget.PaddingPt > 0 ? 0 : Math.Abs(c.ErrorPt) switch { <= 0.1 => 0, <= 0.25 => 1, _ => 2 })
            // Someone chose the words of their own list for this file.
            .ThenByDescending(c => c.Word!.Sources.Contains(CandidateWords.CallersList))
            .ThenByDescending(c => c.Word!.SourceCount)
            .ThenByDescending(c => c.Word!.IsName)
            .ThenByDescending(c => c.Word!.Mentions)
            .ThenBy(c => Math.Abs(c.ErrorPt));

    /// <summary>
    /// Which named formats fit the budget, plus the open-ended classes the
    /// character range admits. A fixed format is tested by MEASURING its sample
    /// rather than counting characters, because a proportional font makes
    /// "ten digits" and "ten letters" very different widths.
    /// </summary>
    private static IReadOnlyList<string> FittingPatternClasses(WidthBudget budget, LineMeasure line, double tolerancePt)
    {
        var fitting = new List<string>();

        foreach (var (name, sample) in FixedFormats)
            if (line.WidthPt(sample) is { } width && budget.ErrorOf(width, tolerancePt) != null) fitting.Add(name);

        // Open-ended classes: stated as ranges, since any length in the range
        // is admissible. Digits are measured separately because most text fonts
        // give them a single tabular width, which makes "digits only" a much
        // tighter statement than the letter range.
        if (line.WidthPt("0") is { } digitWidth and > 0)
        {
            var digits = (int)Math.Round(budget.UpperPt / digitWidth);
            if (digits >= 1 && budget.ErrorOf(digits * digitWidth, tolerancePt) != null)
                fitting.Add($"exactly {digits} digit(s)");
        }

        return fitting;
    }

    /// <summary>Rendered width in points in one of the standard 14, or -1 when any character lacks a metric.</summary>
    internal static double MeasureWidth(string text, string baseFont, double fontSizePt) =>
        FontRuler.Standard(baseFont) is { } ruler ? new LineMeasure(ruler, fontSizePt).WidthPt(text) ?? -1 : -1;

    /// <summary>
    /// Plain wording for the report. Deliberately not a percentage: "narrowed"
    /// is honest about a shortlist without implying a probability nothing here
    /// measured.
    /// </summary>
    private static string DescribeConfidence(int fitCount, int considered) => considered == 0
        ? "no dictionary — length and pattern constraints only"
        : fitCount switch
        {
            0 => "nothing in the dictionary fits",
            1 => "fits exactly",
            <= 10 => "narrowed",
            _ => "wide open",
        };

    private static FitReport Empty(double widthPt, string font, double size, string note) => new()
    {
        WidthPt = Math.Round(widthPt, 2),
        Font = font,
        FontSizePt = size,
        MinCharacters = 0,
        MaxCharacters = 0,
        PatternClasses = Array.Empty<string>(),
        Candidates = Array.Empty<Candidate>(),
        CandidatesConsidered = 0,
        BitsLeaked = 0,
        Confidence = "not analysable",
        MetricNote = note,
    };

    /// <summary>One-line human summary, the shape #1589 asks the CLI to print.</summary>
    public static string Describe(FitReport report)
    {
        if (report.MinCharacters == 0)
            return string.Create(CultureInfo.InvariantCulture,
                $"{report.WidthPt}pt gap — {report.MetricNote}");

        var patterns = report.PatternClasses.Count > 0
            ? string.Join("; ", report.PatternClasses)
            : "no named pattern fits";
        var top = report.Candidates.Count > 0
            ? $", top: {string.Join(", ", report.Candidates.Take(3).Select(c => c.Text))}"
            : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"{report.WidthPt}pt in {report.Font} {report.FontSizePt}pt — " +
            $"{report.MinCharacters}-{report.MaxCharacters} characters; {patterns}; " +
            $"{report.CandidatesFit} of {report.CandidatesConsidered} dictionary word(s) fit " +
            $"({report.BitsLeaked} bits, {report.Confidence}){top}");
    }
}
