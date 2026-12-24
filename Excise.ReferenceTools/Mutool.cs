namespace Excise.Rendering.Verification;

/// <summary>
/// <c>mutool</c>, MuPDF's command-line tool, as a reference for tests and developer tools.
/// Always run as a separate process, never linked or bundled (it is AGPL). Nothing Excise
/// ships runs it (#2686).
/// </summary>
internal static class Mutool
{
    // mutool exits non-zero when invoked without a real command (even --version returns 1), so the
    // probe is "does it launch", not "does it succeed".
    private static readonly Lazy<bool> _available = new(() => ReferenceProcess.IsLaunchable("mutool", 2000, "draw"));

    /// <summary>True when <c>mutool</c> is on PATH and launches.</summary>
    public static bool IsAvailable => _available.Value;
}
