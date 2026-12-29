using System.Collections.Generic;
using System.Diagnostics.Metrics;
using Excise.App.Services;

namespace Excise.PerfScenarios;

/// <summary>
/// The scenario runner's two instruments (#1497). They are on the app's own meter, so that they land in
/// the same metrics file as everything the app records and split it by step.
/// </summary>
internal static class ScenarioMetrics
{
    private static readonly Histogram<double> StepDuration = AppMetrics.Meter.CreateHistogram<double>(
        "excise.app.perf_scenario.step.duration", "ms",
        "Wall time of one in-app performance-scenario step, tagged by scenario, step and op (#1497). " +
        "Recorded only while EXCISE_PERF_SCENARIO names a scenario file; the marker's purpose is to " +
        "segment the metrics JSONL by step, so band render times and cache bytes can be attributed to " +
        "the interaction that caused them.");

    private static readonly Histogram<double> SampleWindowDuration = AppMetrics.Meter.CreateHistogram<double>(
        "excise.app.perf_scenario.sample_window.duration", "ms",
        "Wall time the scenario runner held still at a step boundary so the outer harness could take " +
        "its footprint/vmmap samples off a quiescent process (#1497). Reported separately and never " +
        "charged to the step it follows — the harness's own cost has to be visible, not hidden in a step.");

    /// <summary>
    /// Mark a performance-scenario step boundary in the metrics JSONL (#1497).
    /// </summary>
    /// <remarks>
    /// A <c>Histogram.Record</c> invokes the <c>MeterListener</c> callback
    /// synchronously on the calling thread, so the line is written and flushed
    /// at the boundary rather than on the sink's next interval tick. That is
    /// what makes the marker usable as a segmentation point for the
    /// <c>measurement</c> lines around it.
    /// </remarks>
    internal static void RecordStep(string scenario, string step, string op, double wallMs)
    {
        if (!StepDuration.Enabled) return;
        StepDuration.Record(wallMs,
            new KeyValuePair<string, object?>("scenario", scenario),
            new KeyValuePair<string, object?>("step", step),
            new KeyValuePair<string, object?>("op", op));
    }

    /// <summary>Mark how long a boundary held still for the outer sampler (#1497).</summary>
    internal static void RecordSampleWindow(string scenario, string step, double wallMs)
    {
        if (!SampleWindowDuration.Enabled) return;
        SampleWindowDuration.Record(wallMs,
            new KeyValuePair<string, object?>("scenario", scenario),
            new KeyValuePair<string, object?>("step", step));
    }
}
