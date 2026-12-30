using Excise.Objects.Localization;
using Excise.Objects.Primitives;

namespace Excise.Safety;

/// <summary>What a finding says about the file.</summary>
internal enum SafetyLevel
{
    /// <summary>Common in ordinary files, such as the scripts of a form. It doesn't change the result.</summary>
    Note,

    /// <summary>The file is broken, and what Excise shows may not be all of it.</summary>
    Damaged,

    /// <summary>Known from attacks, and hardly ever in an ordinary file.</summary>
    Suspicious,
}

/// <summary>What was found. <see cref="SafetyFinding.Text"/> has the sentence for each.</summary>
internal enum SafetyFindingKind
{
    // Suspicious
    ProgramStartsByItself,
    LinkStartsProgram,
    AddressContactedByItself,
    FileOpensByItself,
    NetworkFileByItself,
    ContentFromElsewhere,
    AttackScript,
    ScriptActsByItself,
    AttachedProgram,
    MisleadingAttachmentName,
    HugeData,
    ActionLoop,
    RepeatedDrawing,
    BeginsAsAnotherFile,
    AnotherFileAfterEnd,
    FormReadsOutsideFile,

    // Damaged
    Repaired,
    UnreadableObjects,
    DamagedData,
    UnreadablePages,
    BookmarkLoop,

    // Notes
    Scripts,
    LinksToFiles,
    Attachments,
    DataAfterEnd,
}

/// <summary>One thing the scan found.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Detail">The name, address or function it is about, ready to show; empty when there is none.</param>
/// <param name="Count">How many of them, or for <see cref="SafetyFindingKind.DataAfterEnd"/> how many bytes.</param>
/// <param name="PageNumber">The first page it is on; null when it belongs to no page.</param>
internal sealed record SafetyFinding(SafetyFindingKind Kind, string Detail = "", long Count = 1, int? PageNumber = null)
{
    public SafetyLevel Level => Kind switch
    {
        <= SafetyFindingKind.FormReadsOutsideFile => SafetyLevel.Suspicious,
        <= SafetyFindingKind.BookmarkLoop => SafetyLevel.Damaged,
        _ => SafetyLevel.Note,
    };

    /// <summary>One plain sentence.</summary>
    public string Text => Kind switch
    {
        SafetyFindingKind.ProgramStartsByItself => MessageText.Format(Messages.ItTriesToStartAProgram, Detail),
        SafetyFindingKind.LinkStartsProgram => MessageText.Format(Messages.ALinkInItStartsAProgram, Detail),
        SafetyFindingKind.AddressContactedByItself => MessageText.Format(Messages.ItTriesToContactAnAddress, Detail),
        SafetyFindingKind.FileOpensByItself => MessageText.Format(Messages.ItTriesToOpenAnotherFile, Detail),
        SafetyFindingKind.NetworkFileByItself => MessageText.Format(Messages.ItTriesToOpenANetworkFile, Detail),
        SafetyFindingKind.ContentFromElsewhere => MessageText.Format(Messages.PartOfItsContentIsElsewhere, Detail),
        SafetyFindingKind.AttackScript => MessageText.Format(Messages.AScriptInItLooksLikeAnAttack, Detail),
        SafetyFindingKind.ScriptActsByItself => MessageText.Format(Messages.AScriptInItReachesOutside, Detail),
        SafetyFindingKind.AttachedProgram => MessageText.Format(Messages.AProgramIsAttached, Detail),
        SafetyFindingKind.MisleadingAttachmentName => MessageText.Format(Messages.AnAttachmentsNameHidesItsType, Detail),
        SafetyFindingKind.HugeData => MessageText.Format(Messages.ItUnpacksToAHugeSize, Detail),
        SafetyFindingKind.ActionLoop => Messages.ItsActionsRunInALoop,
        SafetyFindingKind.RepeatedDrawing => Messages.ItsDrawingsRepeatEachOther,
        SafetyFindingKind.BeginsAsAnotherFile => MessageText.Format(Messages.ItIsAlsoAnotherKindOfFile, Detail),
        SafetyFindingKind.AnotherFileAfterEnd => MessageText.Format(Messages.AnotherFileFollowsItsEnd, Detail),
        SafetyFindingKind.FormReadsOutsideFile => MessageText.Format(Messages.ItsFormAsksForAnOutsideFile, Detail),
        SafetyFindingKind.Repaired => Detail,
        SafetyFindingKind.UnreadableObjects => MessageText.Plural(Messages.ResourceManager, nameof(Messages.PartsOfItAreDamaged_Other), (int)Count),
        SafetyFindingKind.DamagedData => MessageText.Plural(Messages.ResourceManager, nameof(Messages.CompressedPartsAreDamaged_Other), (int)Count),
        SafetyFindingKind.UnreadablePages => MessageText.Format(Messages.ItsPagesCouldNotBeRead, Detail),
        SafetyFindingKind.BookmarkLoop => Messages.ItsBookmarksLeadInACircle,
        SafetyFindingKind.Scripts => MessageText.Plural(Messages.ResourceManager, nameof(Messages.ItContainsScripts_Other), (int)Count),
        SafetyFindingKind.LinksToFiles => MessageText.Plural(Messages.ResourceManager, nameof(Messages.LinksOpenOtherFiles_Other), (int)Count),
        SafetyFindingKind.Attachments => MessageText.Plural(Messages.ResourceManager, nameof(Messages.FilesAreAttached_Other), (int)Count),
        SafetyFindingKind.DataAfterEnd => MessageText.Format(Messages.DataFollowsItsEnd, Count),
        _ => Kind.ToString(),
    };
}

/// <summary>The result for a file, from <see cref="SafetyReport.Findings"/>.</summary>
internal enum SafetyResult
{
    /// <summary>Not "safe": a new kind of attack can look like an ordinary file.</summary>
    NothingFound,
    Damaged,
    Suspicious,

    /// <summary>The file could not be opened, or not in time, so nothing can be said about it.</summary>
    NotChecked,
}

/// <summary>What <see cref="SafetyScanner"/> found in one file.</summary>
/// <param name="Findings">The suspicious ones first, then the damage, then the notes.</param>
/// <param name="NotCheckedReason">Why the file could not be checked; null when it could.</param>
/// <param name="NeedsPassword">It could not be checked because no password, or a wrong one, was given.</param>
internal sealed record SafetyReport(IReadOnlyList<SafetyFinding> Findings, string? NotCheckedReason = null, bool NeedsPassword = false)
{
    public SafetyResult Result =>
        Has(SafetyLevel.Suspicious) ? SafetyResult.Suspicious
        : NotCheckedReason != null ? SafetyResult.NotChecked
        : Has(SafetyLevel.Damaged) ? SafetyResult.Damaged
        : SafetyResult.NothingFound;

    private bool Has(SafetyLevel level) => Findings.Any(f => f.Level == level);
}

/// <summary>Collects findings, each kind and detail once.</summary>
/// <param name="removals">
/// Gets how to take each thing out of the document, for <see cref="SafetyCleaner"/>: what removes a finding is said
/// where it is found, so the two cannot drift apart. Null for a scan alone.
/// </param>
internal sealed class SafetyFindings(List<Action>? removals = null)
{
    /// <summary>A hostile file can hold any number of them, and a person needs a few.</summary>
    private const int MaxPerKind = 10;
    private const int MaxDetailLength = 200;

    private readonly Dictionary<(SafetyFindingKind, string), SafetyFinding> _found = [];
    private readonly Dictionary<SafetyFindingKind, int> _perKind = [];

    /// <summary>The findings are for a cleaning, which needs all of them and not just the first.</summary>
    public bool ForCleaning => removals != null;

    /// <param name="kind">What it is.</param>
    /// <param name="detail">The name, address or function it is about.</param>
    /// <param name="page">The page it is on.</param>
    /// <param name="count">How many.</param>
    /// <param name="remove">Takes it out of the document. It runs once all checks are done.</param>
    public void Add(SafetyFindingKind kind, string? detail = "", int? page = null, long count = 1, Action? remove = null)
    {
        if (remove != null)
            removals?.Add(remove);
        detail = Shown(detail);
        if (_found.TryGetValue((kind, detail), out var known))
        {
            _found[(kind, detail)] = known with { Count = known.Count + count };
            return;
        }
        var ofKind = _perKind.GetValueOrDefault(kind);
        if (ofKind >= MaxPerKind)
            return;
        _perKind[kind] = ofKind + 1;
        _found[(kind, detail)] = new(kind, detail, count, page);
    }

    public IReadOnlyList<SafetyFinding> ToList() =>
        [.. _found.Values.OrderByDescending(f => f.Level).ThenBy(f => f.Kind).ThenBy(f => f.PageNumber ?? 0)];

    /// <summary>The detail comes from the file: direction controls and line breaks in it must not change how it reads.</summary>
    private static string Shown(string? detail)
    {
        detail = (detail ?? "").Trim();
        if (detail.Length > MaxDetailLength)
            detail = detail[..MaxDetailLength] + "…";
        return UnicodeTextSafety.EscapeForDisplay(detail);
    }
}
