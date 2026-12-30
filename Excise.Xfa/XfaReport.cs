namespace Excise.Core.Xfa;

/// <summary>
/// Collects what a layout run left out or approximated, counted by kind, so
/// the result can say it instead of looking complete.
/// </summary>
internal sealed class XfaReport
{
    private readonly Dictionary<string, int> _notes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _scriptEvents = new(StringComparer.Ordinal);

    public void Note(string what)
    {
        _notes.TryGetValue(what, out var count);
        _notes[what] = count + 1;
    }

    /// <summary>Take over the notes of <paramref name="other"/>, as if they had been made here.</summary>
    public void NoteAll(XfaReport other)
    {
        foreach (var (what, count) in other._notes)
            _notes[what] = _notes.GetValueOrDefault(what) + count;
    }

    /// <summary>Record a script that did not run, by the event that would run it.</summary>
    public void Script(string activity)
    {
        _scriptEvents.TryGetValue(activity, out var count);
        _scriptEvents[activity] = count + 1;
    }

    /// <summary>
    /// A script that is not run would add sections or rows as soon as the form opens (#2640), so what is laid
    /// out is not all of it. One that waits for a button or an answer does not count: the form is whole until
    /// then, and the Form rows panel can add the section.
    /// </summary>
    public bool ScriptsAddSections { get; private set; }

    /// <summary>Look at a script the form carries, for <see cref="ScriptsAddSections"/>.</summary>
    public void ScriptText(string activity, string text)
    {
        if (activity is "initialize" or "calculate" or "validate" or "ready" or "docReady" && AddsInstances.Any(call => text.Contains(call, StringComparison.Ordinal)))
            ScriptsAddSections = true;
    }

    // The instance manager's methods that add an occurrence of a subform (XFA 3.3, "Scripting Object Model").
    private static readonly string[] AddsInstances = ["addInstance(", "insertInstance(", "setInstances("];

    public IReadOnlyList<string> Notes => _notes
        .OrderBy(kv => kv.Key, StringComparer.Ordinal)
        .Select(kv => kv.Value == 1 ? kv.Key : $"{kv.Key} (×{kv.Value})")
        .ToList();

    /// <summary>Scripts found and not run, by event: those that were counted, minus those that ran.</summary>
    public IReadOnlyDictionary<string, int> ScriptEvents => _scriptEvents
        .Select(kv => (kv.Key, Left: kv.Value - _ranOnce.Count(r => r.Activity == kv.Key)))
        .Where(t => t.Left > 0)
        .ToDictionary(t => t.Key, t => t.Left, StringComparer.Ordinal);

    private readonly Dictionary<string, int> _scriptsRun = new(StringComparer.Ordinal);
    private readonly HashSet<(string Activity, object Script)> _ranOnce = new();
    private readonly List<string> _scriptFailures = new();
    private readonly List<string> _messages = new();
    private readonly HashSet<string> _scriptWrites = new(StringComparer.Ordinal);

    /// <summary>A script ran to the end. A calculation can run several times; <paramref name="script"/> tells it is the same one.</summary>
    public void ScriptRan(string activity, object script)
    {
        _ranOnce.Add((activity, script));
        _scriptsRun.TryGetValue(activity, out var n);
        _scriptsRun[activity] = n + 1;
    }

    /// <summary>A message a script shows (#2754), as the form words it.</summary>
    public void Message(string text)
    {
        if (_messages.Count < MaxMessages && !_messages.Contains(text)) _messages.Add(text);
    }

    /// <summary>Messages kept from one layout or one fill.</summary>
    internal const int MaxMessages = 10;

    public IReadOnlyList<string> Messages => _messages;

    /// <summary>A script failed and its writes were undone.</summary>
    public void ScriptFailed(string what)
    {
        if (_scriptFailures.Count < 50 && !_scriptFailures.Contains(what)) _scriptFailures.Add(what);
    }

    /// <summary>A script wrote a value onto the named field. Recorded because it is derived data.</summary>
    public void ScriptWrote(string field)
    {
        if (_scriptWrites.Count < 200) _scriptWrites.Add(field);
    }

    public IReadOnlyDictionary<string, int> ScriptsRun => _scriptsRun;
    public IReadOnlyList<string> ScriptFailures => _scriptFailures;

    /// <summary>
    /// #2689: why a calculated value on the page may be wrong: the scripts that failed, and the limits that
    /// stopped the rest (which <see cref="Notes"/> also lists).
    /// </summary>
    public IReadOnlyList<string> CalculationProblems =>
        [.. _scriptFailures, .. Notes.Where(n => n.StartsWith(LimitNote, StringComparison.Ordinal))];

    /// <summary>How a note begins that says a limit stopped the form's scripts.</summary>
    internal const string LimitNote = "Form scripts:";

    public IReadOnlyCollection<string> ScriptWrites => _scriptWrites;
}
