namespace Excise.XfaJavaScript;

/// <summary>Bounds for one script run. Every statement, call and constructed value ticks these.</summary>
public sealed class JsLimits
{
    /// <summary>Longest script accepted, in characters.</summary>
    public int MaxScriptLength { get; init; } = 512 * 1024;

    /// <summary>Most tokens read from one script.</summary>
    public int MaxTokens { get; init; } = 200_000;

    /// <summary>Deepest nesting of expressions, blocks and calls.</summary>
    public int MaxDepth { get; init; } = 200;

    public long MaxSteps { get; init; } = 2_000_000;

    public int MaxCallDepth { get; init; } = 64;

    public int MaxStringLength { get; init; } = 1_000_000;

    /// <summary>Characters of strings built during the run, in total.</summary>
    public long MaxTotalStringChars { get; init; } = 4_000_000;

    /// <summary>Objects and arrays created during the run.</summary>
    public int MaxObjects { get; init; } = 50_000;

    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromSeconds(2);
}
