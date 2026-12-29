using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Excise.Core.Document;

namespace Excise.Core.Redaction.Recovery;

/// <summary>
/// #1690 — which recovery channels the tool is FOCUSED on, and which are
/// DEFERRED. One authority, keyed by channel name, so the engine, the CLI and
/// the bench cannot disagree about what was graded.
///
/// <para><b>The decision (Marc, 2026-09-20).</b> <c>excise unredact</c> focuses
/// on TEXT recovery. The attack that breaks excise's own guarantee is a text
/// attack (the PoPETs 2023 glyph-shift work, #1689), and text is the only
/// channel with crisp ground truth: a recovered string either matches or it
/// does not, and mutool and pdftotext can confirm it independently. Nothing
/// else here can be graded that honestly.</para>
///
/// <para><b>Deferred is not deleted.</b> Every deferred channel is still
/// implemented, still tested, and still reachable — it simply does not run
/// unless asked for, is not counted in the headline, and is not what the bench
/// is tuned on. See <see cref="LimitationsFor"/> for what that costs, which any
/// report that skips them has to say out loud.</para>
/// </summary>
public enum RecoveryTier
{
    /// <summary>Focus: deterministic text recovery, graded, independently confirmable.</summary>
    Text = 1,

    /// <summary>Deferred (#1690): present, tested, opt-in, not graded.</summary>
    Deferred = 2,
}

/// <summary>#1690 — the channel → tier map, and the wording that goes with it.</summary>
public static class RecoveryChannelTiers
{
    /// <summary>
    /// The CLI flag that turns the deferred channels back on. Named here rather
    /// than in the CLI so every "how do I get this back?" string in the engine
    /// and the bench quotes the same one.
    /// </summary>
    public const string OptInFlag = "--images";

    /// <summary>
    /// ⚠️ #1690 — what the deferral COSTS, in one sentence per deferred
    /// channel that did not run, to be printed next to the score rather than
    /// buried in a footnote.
    ///
    /// <para><b>Built from what was SKIPPED, never asserted.</b> A fixed
    /// sentence claims a blind spot the moment one of these channels does run,
    /// which is the same species of error as claiming coverage the report does
    /// not have. Pass the report's own <c>ChannelsSkipped</c> keys and this
    /// returns a line only for the deferred channels genuinely absent.</para>
    ///
    /// <para>Worded narrowly on purpose. It is <b>not</b> "blind to scanned
    /// documents": a scanned page whose invisible OCR text layer survives under
    /// the box is still recovered, by the Tier 1 hidden-text channel
    /// (<c>text-render-mode-3</c> in the failure-mode registry). The hole is the
    /// page where the box covers PIXELS and no text layer survives beneath
    /// it — which is the common shape in court records.</para>
    /// </summary>
    /// <param name="skippedChannels">
    /// The channels a report declares skipped. Non-deferred names are ignored:
    /// a channel skipped for some other reason already carries its own reason.
    /// </param>
    /// <returns>
    /// One limitation line per deferred channel that did not run, plus the
    /// document-class sentence when an image channel is among them. Empty when
    /// every deferred channel ran — in which case the report has no #1690
    /// blind spot to declare.
    /// </returns>
    public static IReadOnlyList<string> LimitationsFor(IEnumerable<string>? skippedChannels)
    {
        if (skippedChannels == null) return Array.Empty<string>();

        var absent = skippedChannels
            .Where(channel => channel != null && Deferred.ContainsKey(channel))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(channel => channel, StringComparer.Ordinal)
            .ToList();
        if (absent.Count == 0) return Array.Empty<string>();

        var lines = new List<string>(absent.Count + 1);

        // The document-class sentence comes FIRST and only when an image
        // channel is absent, because that is the coverage hole a reader has to
        // act on. With only the OCR channel absent the pixels under a box are
        // still reported present, so the hole is narrower and the sentence
        // would overstate it.
        if (absent.Contains(RecoveryScanner.Channels.CoveredImage, StringComparer.Ordinal) ||
            absent.Contains(RecoveryScanner.Channels.ImageLayer, StringComparer.Ordinal))
        {
            lines.Add(
                "Not checked: a page whose redaction box covers PIXELS, with no surviving " +
                "text layer beneath it, is reported as holding nothing. Add --images to look.");
        }

        foreach (var channel in absent)
            lines.Add($"{channel}: {Deferred[channel]}");

        return lines;
    }

    private static readonly Dictionary<string, string> Deferred = new(StringComparer.Ordinal)
    {
        // #2413: OCR was removed, so this channel never runs. It stays in the
        // vocabulary so every report names what it did not check.
        [RecoveryScanner.Channels.OcrDifferential] =
            "not available: excise has no OCR, so text inside images was not checked. " +
            "A word painted into a scanned or pictured page under a mark is not reported.",

        // No crisp ground truth for "recovered": an image under a box is
        // PresentOnly, never a value, so there is nothing to grade a match
        // against.
        [RecoveryScanner.Channels.CoveredImage] =
            "not checked by default: raster content under a mark is reported present-only, never as a " +
            "value, so there is no exact answer to grade a recovery against. Add " + OptInFlag + ".",

        [RecoveryScanner.Channels.ImageLayer] =
            "not checked by default: an orphaned or fully masked image original is reported " +
            "present-only, never as a value, so there is no exact answer to grade a recovery " +
            "against. Add " + OptInFlag + ".",
    };

    /// <summary>
    /// The tier of a channel. An unknown name is <see cref="RecoveryTier.Text"/>:
    /// a channel added without a tier decision is graded, which is the failure
    /// that gets noticed. The opposite default would silently drop a new text
    /// channel out of the headline.
    /// </summary>
    public static RecoveryTier TierOf(string channel) =>
        channel != null && Deferred.ContainsKey(channel) ? RecoveryTier.Deferred : RecoveryTier.Text;

    public static bool IsDeferred(string channel) => TierOf(channel) == RecoveryTier.Deferred;

    /// <summary>
    /// Why this channel did not run, phrased for <c>ChannelsSkipped</c>: what
    /// was deferred, why, and the exact flag that brings it back.
    /// </summary>
    public static string DeferralReason(string channel) =>
        channel != null && Deferred.TryGetValue(channel, out var reason)
            ? reason
            : throw new ArgumentException($"'{channel}' is not a deferred channel", nameof(channel));
}

/// <summary>
/// #1690 — what a scan is asked to run. Defaults to the Tier 1 text focus.
///
/// <para>⚠️ The default is the same in the LIBRARY as in the CLI, deliberately.
/// #1665 is in this very file's neighbourhood: the CLI held the only correct
/// call and every library caller silently got a different channel set. A
/// default that differed by caller would rebuild that.</para>
/// </summary>
/// <param name="IncludeDeferredChannels">
/// Run the Tier 2 channels too (<see cref="RecoveryTier.Deferred"/>).
/// When false they are declared SKIPPED with their reason, never silently
/// omitted.
/// </param>
public sealed record RecoveryScanOptions(bool IncludeDeferredChannels = false)
{
    /// <summary>The Tier 1 text focus (#1690).</summary>
    public static readonly RecoveryScanOptions Default = new();

    /// <summary>Every channel this assembly can run, deferred ones included.</summary>
    public static readonly RecoveryScanOptions IncludingDeferred = new(IncludeDeferredChannels: true);

    /// <summary>Words to test against the gap under each mark, collected from files. They only ever give candidates.</summary>
    public CandidateWords? Words { get; init; }

    /// <summary>Whether to test the words and names that are still readable in the file itself, too.</summary>
    public bool UseOwnWords { get; init; }

    /// <summary>Told how much of the scan is done, from 0 to 100.</summary>
    internal IProgress<int>? Progress { get; init; }

    /// <summary>
    /// Draws a page, to find the dark boxes in the picture of a scan. This assembly cannot, so without it that
    /// channel is reported as skipped.
    /// </summary>
    internal Func<PdfPage, CancellationToken, ScanPicture>? DrawPage { get; init; }
}
