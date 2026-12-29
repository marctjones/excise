using System.Diagnostics;

namespace Excise.XfaJavaScript;

/// <summary>What one script run has used of its <see cref="JsLimits"/>.</summary>
internal sealed class JsBudget(JsLimits limits, CancellationToken cancellation)
{
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly Dictionary<JsFunctionCode, int> _calls = [];
    private long _steps;
    private long _stringChars;
    private long _objects;

    public JsLimits Limits => limits;

    public long Steps => _steps;

    /// <summary>How often the script has asked the host for something, or told it.</summary>
    public long HostUses { get; set; }

    /// <summary>How often the script has read the clock.</summary>
    public long ClockReads { get; set; }

    /// <summary>Work of the library on something large, such as a search through a long text: a step for each 256.</summary>
    public void Work(int size)
    {
        for (var i = 0; i < size; i += 256) Step();
    }

    /// <summary>A function of the script is called, <paramref name="depth"/> calls inside each other.</summary>
    public void Call(JsFunctionCode code, int depth)
    {
        Step();
        if (depth > limits.MaxCallDepth)
            throw new JsRefuseException($"{Named(code)} is {limits.MaxCallDepth} calls deep and would go on", JsLimit.Rounds);
        ref var calls = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_calls, code, out _);
        if (++calls > limits.MaxCalls)
            throw new JsRefuseException($"{Named(code)} was called more than {limits.MaxCalls} times", JsLimit.Rounds);
    }

    private static string Named(JsFunctionCode code) => $"the function {(code.Name.Length == 0 ? "" : $"'{code.Name}' ")}on {code.Place}";

    /// <summary>One unit of work.</summary>
    public void Step()
    {
        if (++_steps > limits.MaxSteps)
            throw new JsRefuseException($"step count over {limits.MaxSteps}", JsLimit.Time);
        if ((_steps & 0xFF) == 1) CheckTime();
    }

    public void CheckTime()
    {
        cancellation.ThrowIfCancellationRequested();
        if (Stopwatch.GetElapsedTime(_started) > limits.TimeLimit)
            throw new JsRefuseException($"time over {limits.TimeLimit.TotalSeconds:0.#} s", JsLimit.Time);
    }

    /// <summary>Say how long a string will be before it is built, so an oversized one never is.</summary>
    public void ReserveString(long length)
    {
        CheckLength(length);
        _stringChars += length;
        if (_stringChars > limits.MaxTotalStringChars)
            throw new JsRefuseException($"string total over {limits.MaxTotalStringChars} characters", JsLimit.Memory);
    }

    /// <summary>A text of this length may be made at all.</summary>
    public void CheckLength(long length)
    {
        if (length > limits.MaxStringLength)
            throw new JsRefuseException($"string length over {limits.MaxStringLength}", JsLimit.Memory);
    }

    /// <summary>Say how many objects or array elements will be made before they are.</summary>
    public void ReserveObjects(long count)
    {
        _objects += count;
        if (_objects > limits.MaxObjects)
            throw new JsRefuseException($"object count over {limits.MaxObjects}", JsLimit.Memory);
    }
}
