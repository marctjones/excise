using System.Diagnostics;

namespace Excise.XfaJavaScript;

/// <summary>What one script run has used of its <see cref="JsLimits"/>.</summary>
internal sealed class JsBudget(JsLimits limits, CancellationToken cancellation)
{
    private readonly long _started = Stopwatch.GetTimestamp();
    private long _steps;
    private long _stringChars;
    private long _objects;

    /// <summary>One unit of work.</summary>
    public void Step()
    {
        if (++_steps > limits.MaxSteps)
            throw new JsRefuseException($"step count over {limits.MaxSteps}");
        if ((_steps & 0xFF) == 1) CheckTime();
    }

    public void CheckTime()
    {
        cancellation.ThrowIfCancellationRequested();
        if (Stopwatch.GetElapsedTime(_started) > limits.TimeLimit)
            throw new JsRefuseException($"time over {limits.TimeLimit.TotalSeconds:0.#} s");
    }

    /// <summary>Say how long a string will be before it is built, so an oversized one never is.</summary>
    public void ReserveString(long length)
    {
        if (length > limits.MaxStringLength)
            throw new JsRefuseException($"string length over {limits.MaxStringLength}");
        _stringChars += length;
        if (_stringChars > limits.MaxTotalStringChars)
            throw new JsRefuseException($"string total over {limits.MaxTotalStringChars} characters");
    }

    /// <summary>Say how many objects or array elements will be made before they are.</summary>
    public void ReserveObjects(long count)
    {
        _objects += count;
        if (_objects > limits.MaxObjects)
            throw new JsRefuseException($"object count over {limits.MaxObjects}");
    }
}
