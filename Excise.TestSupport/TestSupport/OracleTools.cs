using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Excise.TestSupport;

/// <summary>
/// The guard for a test that checks excise against an independent tool (mutool, Ghostscript,
/// pdftocairo, pdftotext, qpdf). A skipped oracle test reports green while checking
/// nothing, so a missing tool FAILS the test. CLAUDE.md, "A tool must not be its own oracle".
/// A machine that does not install the tools (the Linux and Windows runners) sets
/// <c>EXCISE_ALLOW_MISSING_ORACLES=1</c> and the test skips instead.
/// </summary>
public static class OracleTools
{
    public const string AllowMissingVariable = "EXCISE_ALLOW_MISSING_ORACLES";

    public static void Require([DoesNotReturnIf(false)] bool available, string reason)
    {
        if (available) return;
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (Environment.GetEnvironmentVariable(AllowMissingVariable) == "1") Assert.Skip(reason);
        Assert.Fail($"{reason}. An oracle test with no oracle verifies nothing: install the tool, " +
                    $"or set {AllowMissingVariable}=1 to skip.");
    }
}
