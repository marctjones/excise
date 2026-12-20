namespace Excise.Rendering.Verification;

/// <summary>
/// <c>mutool</c>, MuPDF's command-line tool, as an optional runtime dependency of the shipped
/// app (#2367). Excise never links or bundles it: when it is on PATH, the redaction confidence
/// check and <c>unredact</c>'s width corroboration run it as a separate process for an
/// extraction independent of excise's own. Without it the confidence check falls back to OCR,
/// and the report names which checker ran (<c>RedactionConfidenceReport.Oracle</c>).
/// </summary>
internal static class Mutool
{
    // mutool exits non-zero when invoked without a real command (even --version returns 1), so the
    // probe is "does it launch", not "does it succeed".
    private static readonly Lazy<bool> _available = new(() => ReferenceProcess.IsLaunchable("mutool", 2000, "draw"));

    /// <summary>True when <c>mutool</c> is on PATH and launches.</summary>
    public static bool IsAvailable => _available.Value;
}
