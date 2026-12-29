namespace Excise.XfaJavaScript;

/// <summary>
/// Watches one loop while it runs: counts its rounds, and after the first thousand looks for a round that starts
/// exactly as an earlier one did. The round to compare with is replaced each time the count doubles (Brent's
/// method), so a circle of any length is found soon after the loop is in it.
/// </summary>
internal struct JsLoopWatch(string place, JsBudget budget)
{
    private int _rounds;
    private int _saveAt = budget.Limits.LookAfter;
    private JsState? _state;
    private object? _hostState;
    private long _hostUses;
    private long _clockReads;
    private long _stepsSeen;
    private long _allowed;

    /// <summary>A round starts.</summary>
    /// <param name="roots">What the loop can see, asked for only when it is looked at.</param>
    public void Round(Func<IEnumerable<object?>> roots, IJsHost? host)
    {
        if (++_rounds > budget.Limits.MaxRounds)
            throw new JsRefuseException($"the loop on {place} went round more than {budget.Limits.MaxRounds} times", JsLimit.Rounds);
        if (_rounds < budget.Limits.LookAfter) return;

        // Looking may cost a quarter of the loop's own work: a long loop that does end must not be slowed down much.
        _allowed += (budget.Steps - _stepsSeen + 3) / 4;
        _stepsSeen = budget.Steps;
        if (_state != null && _allowed >= 0)
        {
            // The clock never says the same twice, so a loop that waits for it does not repeat itself.
            var cost = 0;
            var same = budget.ClockReads == _clockReads && _state.IsNow(roots(), out cost) && IsHostSame(host);
            _allowed -= cost;
            if (same) throw new JsRefuseException($"the loop on {place} repeats itself and would never end", JsLimit.Repeats);
        }
        if (_rounds >= _saveAt)
        {
            _saveAt = _rounds * 2;
            _state = JsState.Capture(roots());
            _hostState = host?.CaptureState();
            _hostUses = budget.HostUses;
            _clockReads = budget.ClockReads;
        }
    }

    /// <summary>A host that cannot tell what state it is in counts as changed as soon as the script has used it.</summary>
    private readonly bool IsHostSame(IJsHost? host) =>
        budget.HostUses == _hostUses || (_hostState != null && host!.IsInState(_hostState));
}
