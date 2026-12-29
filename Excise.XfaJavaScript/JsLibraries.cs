using System.Collections.Immutable;

namespace Excise.XfaJavaScript;

/// <summary>The libraries one script run uses: started when first asked for, and remembered when the script finishes.</summary>
internal sealed class JsLibraries(JsBudget budget, HashSet<object> changed)
{
    private readonly Dictionary<JsLibrary, Opened> _open = [];

    private readonly record struct Opened(JsScope Scope, Dictionary<string, object?> AtStart);

    /// <summary>The variables of each library in use.</summary>
    public IEnumerable<JsScope> Scopes => _open.Values.Select(o => o.Scope);

    /// <param name="start">Runs the library's own statements.</param>
    public JsScope Open(JsLibrary library, Action<JsLibrary, JsScope> start)
    {
        if (_open.TryGetValue(library, out var opened)) return opened.Scope;
        if (library.Broken != null) throw IsBroken(library);

        var scope = library.Ready;
        if (scope == null)
        {
            scope = new JsScope(null) { Library = library };
            _open[library] = new Opened(scope, []);   // it may name itself
            var uses = budget.HostUses + budget.ClockReads;
            try
            {
                start(library, scope);
            }
            catch (JsThrownException ex)
            {
                library.Broken = ex.Describe();
                throw IsBroken(library);
            }
            catch (JsRefuseException ex) when (ex.Limit == JsLimit.None)
            {
                library.Broken = ex.Construct;
                throw IsBroken(library);
            }
            foreach (var value in JsReach.From(scope, border: null!)) Keep(value);
            Recall(library, scope, askedHost: budget.HostUses + budget.ClockReads != uses);
        }
        _open[library] = new Opened(scope, new Dictionary<string, object?>(scope.Variables, StringComparer.Ordinal));
        return scope;
    }

    /// <summary>The script finished: keep what it left.</summary>
    public void Commit()
    {
        // A search through a whole text ends where it began.
        changed.RemoveWhere(c => c is JsRegExp regExp && regExp.LastIndex == regExp.KeptIndex);
        foreach (var (library, (scope, atStart)) in _open)
        {
            var written = scope.Variables.Where(v => !atStart.TryGetValue(v.Key, out var was) || !IsSame(was, v.Value)).ToList();
            if (written.Count == 0 && changed.Count == 0)
            {
                library.Ready = scope;
                continue;
            }
            var memory = library.Memory!.ToBuilder();
            foreach (var (name, value) in written)
                memory[name] = Remembered(value);
            foreach (var (name, value) in scope.Variables)
                if (JsReach.IsContainer(value) && JsReach.From(value, border: scope).Overlaps(changed)) memory[name] = Remembered(value);
            library.Memory = memory.ToImmutable();
            library.Ready = null;
        }
    }

    /// <summary>The script did not finish: nothing of what it left stays.</summary>
    public void Abandon()
    {
        foreach (var library in _open.Keys) library.Ready = null;
    }

    /// <summary>
    /// Give the variables the values that earlier scripts left. On the first start there are none, and what the library
    /// itself worked out counts from then on, because it may come from answers that change later.
    /// </summary>
    private static void Recall(JsLibrary library, JsScope scope, bool askedHost)
    {
        if (library.Memory != null)
        {
            foreach (var (name, value) in library.Memory) scope.Variables[name] = value is JsDateValue date ? new JsDateValue(date.Time) { Kept = true } : value;
            return;
        }
        library.Memory = askedHost
            ? scope.Variables.Where(v => v.Value is not (JsClosure or JsFunctionValue))
                .ToImmutableDictionary(v => v.Key, v => Remembered(v.Value))
            : ImmutableDictionary<string, object?>.Empty;
    }

    /// <summary>What stays of a value for the next script. A date is a number to a script that reads it, so a copy stays.</summary>
    private static object? Remembered(object? value) => value is JsDateValue date ? new JsDateValue(date.Time)
        : JsConvert.IsPrimitive(value) ? value : JsLibrary.Forgotten;

    private static bool IsSame(object? a, object? b) => ReferenceEquals(a, b)
        || (JsConvert.IsPrimitive(a) && JsConvert.IsPrimitive(b) && Equals(a, b));

    private static void Keep(object value)
    {
        switch (value)
        {
            case JsScope scope: scope.Kept = true; break;
            case JsArrayValue array: array.Kept = true; break;
            case JsPlainObject plain: plain.Kept = true; break;
            case JsDateValue date: date.Kept = true; break;
            case JsRegExp regExp: regExp.KeptIndex = regExp.LastIndex; break;
        }
    }

    private static JsRefuseException IsBroken(JsLibrary library) =>
        new($"the form's own script '{library.Name}' does not run: {library.Broken}");
}
