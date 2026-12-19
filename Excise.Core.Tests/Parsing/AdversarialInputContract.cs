using System;
using System.Threading.Tasks;
using Excise.Core.Parsing;

namespace Excise.Core.Tests.Parsing;

/// <summary>
/// The shared contract the adversarial-input suites assert (#960): on a
/// hostile document excise must either parse it or fail with a *typed* PDF
/// exception. A raw CLR exception (NullReference, IndexOutOfRange, …) is a
/// missing guard; a hang is a missing bound; and a StackOverflowException is
/// worse than either, because .NET cannot catch it — it takes the process
/// down past every timeout and try/catch in the product (#969).
///
/// Kept in one place because three suites assert it —
/// <see cref="HostileStructureTests"/> (hand-built structures),
/// <see cref="StructureAwareFuzzTests"/> (mutated real fixtures), and the
/// pre-existing <see cref="ParserFuzzTests"/> shape it was factored from.
/// </summary>
internal static partial class AdversarialInputContract
{
    /// <summary>
    /// Rethrows as a test failure unless <paramref name="ex"/> is graceful.
    /// <paramref name="repro"/> must identify the exact input — a seed, or a
    /// named structure — because a fuzz failure nobody can reproduce is a
    /// flake report, not a bug report.
    /// </summary>
    public static void AssertGraceful(Exception ex, string repro, byte[] input)
    {
        if (IsGraceful(ex)) return;
        throw new Xunit.Sdk.XunitException(
            $"{repro} (len={input.Length}): excise threw a raw {ex.GetType().Name} " +
            $"(\"{ex.Message}\") on hostile input instead of a typed PdfParseException. " +
            "This is a missing guard — fix the parser, do not widen IsGraceful. First bytes: " +
            BitConverter.ToString(input, 0, Math.Min(32, input.Length)) +
            "\nSTACK:\n" + ex.StackTrace);
    }

    /// <summary>
    /// Runs <paramref name="body"/> under a hard wall-clock budget so a
    /// missing loop bound fails the test in seconds instead of hanging the
    /// suite. Same shape as the #648 cmap-format-12 regression.
    ///
    /// A budget breach cannot cancel the runaway work (there is nothing to
    /// cancel it with — that is the defect being reported), so the worker
    /// thread is left running and the test fails. That is the correct trade:
    /// the run ends either way, and it ends with a diagnosis.
    /// </summary>
    public static async Task WithinBudget(string repro, TimeSpan budget, Action body)
    {
        var work = Task.Run(body);
        var winner = await Task.WhenAny(work, Task.Delay(budget));
        if (winner != work)
            throw new Xunit.Sdk.XunitException(
                $"{repro}: still running after {budget.TotalSeconds:F0}s — a hostile " +
                "structure must be bounded, not merely survivable.");
        await work; // surface the real exception, if any, to the caller
    }
}
