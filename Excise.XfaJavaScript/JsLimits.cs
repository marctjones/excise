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
    public long MaxTotalStringChars { get; init; } = 16_000_000;

    /// <summary>Objects, arrays and array elements created during the run.</summary>
    public int MaxObjects { get; init; } = 200_000;

    /// <summary>Most rounds of one loop, from entering it to leaving it.</summary>
    public int MaxRounds { get; init; } = 100_000;

    /// <summary>Rounds before a loop is first looked at for repeating itself. Few loops of real forms get there, so for them it costs nothing.</summary>
    internal int LookAfter { get; init; } = 1_000;

    /// <summary>Most calls of one of the script's functions.</summary>
    public int MaxCalls { get; init; } = 100_000;

    /// <summary>Most calls of the script's functions inside each other.</summary>
    public int MaxCallDepth { get; init; } = 200;

    /// <summary>Most scripts that start each other inside one run (<see cref="JsScriptCall"/>).</summary>
    public int MaxScriptDepth { get; init; } = 20;

    /// <summary>Longest run. Time inside one host call counts but cannot be interrupted.</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>The clock and time zone a script's dates go by.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>Which bound ended a script.</summary>
public enum JsLimit
{
    /// <summary>None did.</summary>
    None,

    /// <summary>A loop came back to exactly the state it was in before, so it would never have ended.</summary>
    Repeats,

    /// <summary>A loop went round, or a function was called, too many times.</summary>
    Rounds,

    /// <summary>It built too much text or too many objects.</summary>
    Memory,

    /// <summary>It took too many steps or too long.</summary>
    Time,
}
