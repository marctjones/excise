using System.Text.Json.Serialization;

using Excise.Unredact;

namespace Excise.Cli.Commands;

/// <summary>
/// CLI-local delivery models. Engine assemblies retain their own evidence
/// types and do not acquire console, JSON, or System.CommandLine policy.
/// </summary>
internal sealed record UnredactCommandInput(
    string FilePath,
    string Mode,
    string? DictionaryPath,
    double Tolerance,
    int MaxCandidates,
    // Last, with defaults: this is a positional record and every existing
    // caller constructs it positionally.
    string? RestorePath = null,
    bool IncludeVisibleCarriers = false,
    /// <summary>
    /// #1690 — run the DEFERRED (Tier 2) channels as well. Off by default:
    /// <c>excise unredact</c> focuses on text recovery, and the image channels
    /// report presence rather than a value, so nothing grades them. They are
    /// deferred, not deleted — this is the flag that brings them back, and a
    /// report that ran without it says so in its limitations.
    /// </summary>
    bool IncludeDeferred = false,
    /// <summary>
    /// #1707 — how much evidence about the redacted VALUE the caller tolerates
    /// before the run fails: <c>any</c> (default), <c>text</c>,
    /// <c>constrained</c>, <c>present</c>. Null means the default. An
    /// unrecognised value is REFUSED, never defaulted — a misspelling that
    /// silently loosened the threshold would be invisible in a pipeline.
    /// </summary>
    string? FailOn = null,
    /// <summary>Files and folders whose words and names are tested against each gap, besides the redacted file's own.</summary>
    IReadOnlyList<string>? WordFiles = null,
    /// <summary>How many guesses the printed report shows for a mark. The JSON has the first ten.</summary>
    int GuessesShown = UnredactCommandInput.DefaultGuessesShown,
    /// <summary>Also draw the best guess of each mark into the restored copy.</summary>
    bool RestoreGuesses = false,
    /// <summary>Another release of the same document, or null.</summary>
    string? ComparePath = null)
{
    internal const int DefaultGuessesShown = 5;
}

internal enum UnredactMode { Certain, Residue, Both }

internal sealed record UnredactCertainFinding(
    int Page,
    string Text,
    string HiddenBy,
    double? X,
    double? Y,
    double? Confidence = null,
    int? Object = null,
    string? Location = null,
    string? Proximity = null,
    /// <summary>
    /// #1669 — what this finding INDICATES. A link's /URI and text under a
    /// black box are both "text a reader cannot see"; only one of them means a
    /// redaction failed, and a report that lists them at the same volume
    /// buries the second in the first. Measured: 28 of 57 clean court filings
    /// reported something, and metadata plus link targets were 3/4 of it.
    /// </summary>
    [property: JsonConverter(typeof(JsonStringEnumConverter<RecoveryFindingClass>))]
    RecoveryFindingClass Class = RecoveryFindingClass.RedactionResidue)
{
    /// <summary>
    /// A document carrier finding: it has no page position, so the human
    /// output names the object and location instead of (0,0).
    /// </summary>
    [JsonIgnore]
    public bool FromCarrier { get; init; }
}

/// <summary>
/// Content a carrier holds that the scan did not decode into text (an opaque
/// attachment, a thumbnail, an unreadable packet). Reported, never counted as
/// recovered text.
/// </summary>
internal sealed record UnredactPresenceFinding(
    int Page,
    string Carrier,
    string Description,
    int? Object = null,
    string? Location = null);

internal sealed record UnredactResidueFinding(
    int Page,
    double GapWidthPt,
    string Font,
    double SizePt,
    string MetricSource,
    int CandidatesFit,
    double ResidualEntropyBits,
    IReadOnlyList<string> Candidates,
    string Status,
    /// <summary>#2753 — why the page's layout explains this space. Null unless Status is "no-box". For the printed report only.</summary>
    [property: JsonIgnore]
    string? OrdinarySpace = null);

internal sealed record UnredactQuantification(
    int Findings,
    /// <summary>The same as <see cref="Recovered"/>.</summary>
    int FullyRecoverable,
    int WidthResidueGaps,
    double WidthResidueBitsTotal,
    /// <summary>Text read back that a redaction left behind. Without ordinary metadata and the text of a scan (#2975).</summary>
    int Recovered,
    string Corroboration)
{
    /// <summary>Findings that are only the text of a searchable scan. For the printed report.</summary>
    [JsonIgnore]
    public int ScanText { get; init; }

    /// <summary>Findings that are only ordinary metadata. For the printed report.</summary>
    [JsonIgnore]
    public int Metadata { get; init; }
}

/// <summary>
/// #1587 — one redaction mark and how much of it came back. The DENOMINATOR of
/// the report: "12 findings" says nothing about coverage, "3 of 11 marks
/// recovered" does, and a mark nothing recovered only appears here because
/// marks are counted independently of what the channels found.
/// </summary>
/// <summary>
/// #1589 — what could fit a mark nothing recovered. Absent for a mark whose
/// text came back: a candidate list beside a recovered value invites reading
/// the list as competing answers.
/// </summary>
internal sealed record UnredactMarkFit(
    double WidthPt,
    string WidthBasis,
    int MinCharacters,
    int MaxCharacters,
    IReadOnlyList<string> PatternClasses,
    IReadOnlyList<string> TopCandidates,
    int CandidatesFit,
    int CandidatesConsidered,
    double BitsLeaked,
    string Confidence,
    string? Note,
    /// <summary>For each of the top candidates, the files it was found in and in how many. A word that fits is not proof.</summary>
    IReadOnlyList<UnredactCandidateSource> CandidateSources,
    /// <summary>Words that could not be tested, because the font in the file no longer has one of their letters.</summary>
    int CandidatesNotMeasured,
    string MissingLetters);

internal sealed record UnredactCandidateSource(string Text, IReadOnlyList<string> Sources, int SourceCount);

internal sealed record UnredactMarkSummary(
    string Id,
    int Page,
    string Kind,
    string Description,
    IReadOnlyList<double> Rect,
    /// <summary>
    /// recovered | partially-recovered | candidates-only | content-survives |
    /// not-recovered. <c>content-survives</c> (#1707) is the strongest verdict
    /// short of a reading: material is INTACT under this mark and no channel
    /// decoded it. It used to be reported as <c>candidates-only</c>, which reads
    /// as a maybe over what is in fact a confirmed breach.
    /// </summary>
    string Outcome,
    int Findings,
    int CertainFindings,
    UnredactMarkFit? Fit = null,
    UnredactMarkGuesses? Guesses = null,
    /// <summary>What is printed on the mark to say why it is there, such as "(b)(6)" (#3011).</summary>
    string? Label = null);

/// <summary>Words that could have stood under a mark. None of them was read from the file.</summary>
/// <param name="Fitting">How many words fit; the list has the first of them.</param>
/// <param name="Tested">How many were tested; 0 when that isn't known.</param>
internal sealed record UnredactMarkGuesses(int Fitting, int Tested, IReadOnlyList<UnredactGuess> Words);

/// <param name="Strength">The number of clues that don't depend on each other. It is not a probability.</param>
/// <param name="Clues">What speaks for it, such as "width".</param>
/// <param name="FoundIn">The first file or list that its word was taken from, and why it was tested.</param>
/// <param name="FoundInFiles">How many files have it.</param>
internal sealed record UnredactGuess(string Word, int Strength, IReadOnlyList<string> Clues, string? FoundIn, int FoundInFiles);

/// <summary>
/// #1587 — one finding from any channel, in the shared recovery model. Kept
/// alongside the legacy Certain/Residue lists rather than replacing them: the
/// automation surface and the GUI read those, and a report is not the place to
/// break a consumer.
/// </summary>
internal sealed record UnredactModelFinding(
    string Channel,
    /// <summary>
    /// #1690 — <c>text</c> (graded) or <c>deferred</c> (present, measured, not
    /// counted in the headline). On the wire as a string, not the enum's name:
    /// renaming a C# member must not change a contract someone scripts against.
    /// </summary>
    string Tier,
    string Carrier,
    /// <summary>certain | candidate | present-only.</summary>
    string Confidence,
    string? Text,
    IReadOnlyList<string> Candidates,
    double ResidualBits,
    int? Page,
    IReadOnlyList<double>? Rect,
    string? LocationProvenance,
    string? MarkId,
    /// <summary>#2982 — every mark a passage runs over, the first included; null for one mark or none.</summary>
    IReadOnlyList<string>? MarkIds = null)
{
    /// <summary>Ordinary metadata, or the text of a searchable scan: listed, but no redaction gave it away (#2975).</summary>
    [JsonIgnore]
    public RecoveryFindingClass Class { get; init; }
}

/// <summary>
/// #1587 — the recovery model's view of the document: every mark with its
/// outcome, the findings that matched no mark, the ones with no page at all,
/// and which channels actually ran.
/// </summary>
/// <param name="ChannelsSkipped">
/// Channel → why it did not run. Present so a report over four channels cannot
/// be read as one over nine (the #1181 Coverage rule).
/// </param>
internal sealed record UnredactRecoveryModel(
    int Marks,
    int MarksRecovered,
    int MarksPartiallyRecovered,
    int MarksCandidatesOnly,
    /// <summary>#1707 — marks with intact, undecoded material under them.</summary>
    int MarksContentSurvives,
    int MarksNotRecovered,
    IReadOnlyList<UnredactMarkSummary> MarkSummaries,
    IReadOnlyList<UnredactModelFinding> Linked,
    IReadOnlyList<UnredactModelFinding> Unlinked,
    IReadOnlyList<UnredactModelFinding> DocumentLevel,
    IReadOnlyList<string> ChannelsRun,
    IReadOnlyDictionary<string, string> ChannelsSkipped);

/// <summary>#1588 — what `--restore` wrote.</summary>
internal sealed record UnredactRestoreResult(
    string Path,
    int ItemsDrawn,
    int DocumentLevelItems,
    bool SummaryIncluded,
    /// <summary>
    /// ⚠️ #1644 — characters the DRAWN layer could not represent. The page's
    /// own font is WinAnsi; CJK, Cyrillic, Greek and U+0100+ Latin have no byte
    /// in it. Non-zero means the reconstruction understates what was recovered,
    /// and an artifact offered as evidence must not do that silently.
    /// </summary>
    int UndrawableCharacters = 0);

internal sealed record UnredactReport(
    UnredactQuantification Quantification,
    IReadOnlyList<UnredactCertainFinding> Certain,
    IReadOnlyList<UnredactResidueFinding> Residue,
    UnredactRecoveryModel? Recovery = null,
    UnredactRestoreResult? Restore = null,
    IReadOnlyList<UnredactPresenceFinding>? Present = null,
    IReadOnlyList<UnredactCertainFinding>? VisibleDuplicates = null,
    /// <summary>
    /// ⚠️ #1690 — what this report does NOT cover. Built from the channels
    /// actually skipped, so a run that opted a deferred channel back in does
    /// not claim a blind spot it no longer has.
    ///
    /// <para>The JSON always carries the key, as a list, so a missing key is
    /// not mistaken for an older build. In the human output it is printed next to the score — and
    /// next to the all-clear, which is the branch that matters, because a green
    /// tick over a document whose only leak is under a deferred channel is the
    /// false reassurance this tool exists to remove.</para>
    /// </summary>
    IReadOnlyList<string>? Limitations = null,
    /// <summary>#1704: words of the dictionary that fit a mark and stand in the metadata, which sets exit code 3. For the printed report only.</summary>
    [property: JsonIgnore]
    IReadOnlyList<string>? RedactedTermsInMetadata = null,
    /// <summary>Files given for their words that gave none, and why.</summary>
    IReadOnlyList<string>? WordFilesNotRead = null,
    /// <summary>What the comparison with another release found. Null without <c>--compare</c>.</summary>
    UnredactComparison? Comparison = null);

/// <summary>#1704 — the machine contract around one unredact run.</summary>
internal sealed record UnredactJsonEnvelope(
    int SchemaVersion,
    UnredactToolIdentity Tool,
    UnredactInputIdentity? Input,
    string RanAt,
    UnredactOptionsIdentity? Options,
    UnredactReport? Report,
    string? Error);

internal sealed record UnredactToolIdentity(string Name, string Version, string? Commit);

internal sealed record UnredactInputIdentity(string Path, long Bytes, string Sha256);

internal sealed record UnredactOptionsIdentity(
    string Mode,
    string? Dictionary,
    double Tolerance,
    int MaxCandidates,
    string? Restore,
    bool CarriersAll,
    bool Images,
    string FailOn,
    IReadOnlyList<string> WordsFrom,
    string? Compare = null);

internal sealed record UnredactCommandOutcome(
    int ExitCode,
    UnredactReport? Report,
    string? Error)
{
    public static UnredactCommandOutcome Failure(int exitCode, string error) =>
        new(exitCode, null, error);
}
