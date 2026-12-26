namespace Excise.XfaJavaScript;

/// <summary>Bounds for one script run. Reaching one stops the script.</summary>
public sealed class JsLimits
{
    /// <summary>Longest script accepted, in characters.</summary>
    public int MaxScriptLength { get; init; } = 512 * 1024;

    /// <summary>Most tokens read from one script.</summary>
    public int MaxTokens { get; init; } = 200_000;

    /// <summary>Deepest nesting of expressions, blocks and calls.</summary>
    public int MaxDepth { get; init; } = 200;

    /// <summary>Most statements, expressions and conversions in one run.</summary>
    public long MaxSteps { get; init; } = 2_000_000;

    /// <summary>Longest single string a script may build.</summary>
    public int MaxStringLength { get; init; } = 1_000_000;

    /// <summary>Characters of strings built during the run, in total.</summary>
    public long MaxTotalStringChars { get; init; } = 4_000_000;

    /// <summary>Objects, arrays and array elements created during the run.</summary>
    public int MaxObjects { get; init; } = 50_000;

    /// <summary>Longest run. Time inside one host call counts but cannot be interrupted.</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromSeconds(2);
}
