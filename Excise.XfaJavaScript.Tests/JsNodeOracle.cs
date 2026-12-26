using System.Diagnostics;
using Excise.TestSupport;

namespace Excise.XfaJavaScript.Tests;

/// <summary>Node is the independent oracle for stage 1 values. The library is not its own oracle.</summary>
internal static class JsNodeOracle
{
    private static readonly Lazy<string?> NodePath = new(FindNode);

    internal static bool Available => NodePath.Value != null;

    internal static void Require() =>
        OracleTools.Require(Available, "node is not installed, so stage 1 values cannot be checked against another engine");

    internal static string EvalJson(string source)
    {
        var psi = new ProcessStartInfo(NodePath.Value!)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(
            "(()=>{let s='';process.stdin.on('data',d=>s+=d);process.stdin.on('end',()=>{const r=(0,eval)(s);if(r===undefined)process.stdout.write('null');else if(typeof r==='number'&&!Number.isFinite(r))process.stdout.write(String(r));else process.stdout.write(JSON.stringify(r));});})()");
        using var proc = Process.Start(psi)!;
        proc.StandardInput.Write(source);
        proc.StandardInput.Close();
        var output = proc.StandardOutput.ReadToEnd();
        var error = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"node failed for `{source}`: {error}");
        return output;
    }

    private static string? FindNode()
    {
        foreach (var name in new[] { "node", "nodejs" })
        {
            try
            {
                var psi = new ProcessStartInfo(name)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                psi.ArgumentList.Add("--version");
                using var proc = Process.Start(psi);
                if (proc == null) continue;
                proc.WaitForExit(5000);
                if (proc.ExitCode == 0) return name;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
            }
        }
        return null;
    }
}
