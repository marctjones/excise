using System.Diagnostics;
using Excise.Rendering.Verification;
using SkiaSharp;

namespace Excise.ReferenceTools;

/// <summary>
/// The render step shared by the reference renderers: runs the tool through
/// <see cref="ReferenceProcess"/> and maps every way it can end to a
/// <see cref="ReferenceRenderResult"/> status.
/// </summary>
internal static class ReferenceRender
{
    /// <summary>
    /// Runs a tool that renders one page to a PNG and maps every way that can end to its status.
    /// <paramref name="label"/> is what the messages call the tool; <paramref name="locateOutput"/>
    /// returns the PNG the tool wrote, or null when it wrote none.
    /// </summary>
    internal static ReferenceRenderResult RenderPng(Stopwatch sw, string label, string command,
        IEnumerable<string> args, int timeoutMs, Func<string?> locateOutput)
    {
        try
        {
            var run = ReferenceProcess.Run(command, args, timeoutMs);
            if (!run.Started)
                return new ReferenceRenderResult(null, "START_FAILED", "Process.Start returned null", sw.ElapsedMilliseconds);
            if (run.TimedOut)
                return new ReferenceRenderResult(null, "TIMEOUT", $"{label} exceeded {timeoutMs}ms", sw.ElapsedMilliseconds);
            if (run.ExitCode != 0)
                return new ReferenceRenderResult(null, "EXIT_CODE",
                    $"{label} exited {run.ExitCode}: {ReferenceProcess.Trunc(run.Stderr.Trim(), 200)}", sw.ElapsedMilliseconds);

            var outPath = locateOutput();
            if (outPath == null)
                return new ReferenceRenderResult(null, "MISSING_OUTPUT", $"{label} did not write an output PNG", sw.ElapsedMilliseconds);

            var bitmap = SKBitmap.Decode(outPath);
            return bitmap == null
                ? new ReferenceRenderResult(null, "DECODE_ERROR", $"{label} output PNG could not be decoded", sw.ElapsedMilliseconds)
                : new ReferenceRenderResult(bitmap, "OK", null, sw.ElapsedMilliseconds,
                    run.Resources.PeakWorkingSetBytes, run.Resources.CpuMs);
        }
        catch (Exception ex)
        {
            return new ReferenceRenderResult(null, "ERROR", ex.Message, sw.ElapsedMilliseconds);
        }
    }

}
