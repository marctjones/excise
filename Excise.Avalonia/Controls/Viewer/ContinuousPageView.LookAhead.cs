using System.Collections.Generic;
using global::Avalonia;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The continuous view's look-ahead seam: render-ahead lives on
/// <see cref="ContinuousLookAheadScheduler"/>. Tests still reach the counters
/// and the predicted offset through this view.
/// </summary>
internal sealed partial class ContinuousPageView
{
    /// <summary>The pages whose decoded samples render-ahead keeps (tests).</summary>
    internal IReadOnlyCollection<int> ContinuousLookAheadSamplePagesForTests => _lookAhead.SamplePagesForTests;

    internal int ContinuousLookAheadStartCount => _lookAhead.StartCount;
    internal int ContinuousLookAheadCompletedCount => _lookAhead.CompletedCount;
    internal int ContinuousLookAheadCancellationCount => _lookAhead.CancellationCount;

    /// <summary>True while a look-ahead band render is queued or running (tests).</summary>
    internal bool ContinuousLookAheadInFlight => _lookAhead.InFlight;

    /// <summary>True when the in-flight look-ahead render has been told to stop (tests).</summary>
    internal bool ContinuousLookAheadCancellationRequested => _lookAhead.CancellationRequested;

    /// <summary>The cached tiles no visible pass has used yet (tests).</summary>
    internal IReadOnlyCollection<ContinuousTileKey> ContinuousLookAheadTilesForTests => _lookAhead.TilesForTests;

    internal void MaybeScheduleContinuousLookAhead() => _lookAhead.MaybeSchedule();

    /// <summary>
    /// The offset <see cref="ScrollToPageContinuous(int)"/> lands on for
    /// <paramref name="targetPage"/>: the slot's top, clamped the way the
    /// ScrollViewer clamps it. Pure; unit-tested.
    /// </summary>
    internal static Vector PredictedContinuousOffset(
        IReadOnlyList<PdfPageSlot> slots, int targetPage, Vector offset, Size viewport, double extentHeight) =>
        ContinuousLookAheadScheduler.PredictedContinuousOffset(slots, targetPage, offset, viewport, extentHeight);

    /// <summary>
    /// Cancel the look-ahead render whatever it holds (document change,
    /// detach, disable). Its in-flight claims end in its own finally.
    /// </summary>
    internal void CancelContinuousLookAhead() => _lookAhead.CancelContinuousLookAhead();

    /// <summary>
    /// A trim released the look-ahead tiles: cancel a look-ahead render that
    /// the current bands do not need, and do not plan again at this position.
    /// </summary>
    internal void SuppressContinuousLookAheadAfterTrim() => _lookAhead.SuppressContinuousLookAheadAfterTrim();
}
