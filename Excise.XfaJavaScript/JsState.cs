namespace Excise.XfaJavaScript;

/// <summary>
/// Everything a loop can see at one moment, kept to notice when it comes back to exactly that. A loop that does,
/// with nothing from outside having changed, takes the same way again and never ends.
/// </summary>
/// <remarks>
/// It is a list, made by walking from the variables to all they lead to and numbering each object where it is
/// first met. Two moments with the same list are the same but for which object is which, and no script can tell that.
/// Nothing is reduced to a hash, so a loop that would have ended is never taken for one that would not.
/// </remarks>
internal sealed class JsState
{
    private readonly List<Item> _items = [];

    private enum Kind : byte { Value, Object, Again, Size }

    private readonly record struct Item(Kind Kind, object? Value, long Number)
    {
        public bool IsSame(Item other) => Kind == other.Kind && Number == other.Number && (Value, other.Value) switch
        {
            // 0 and -0 differ: 1 / x tells.
            (double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b),
            (string a, string b) => a == b,
            (bool a, bool b) => a == b,
            (JsFunctionValue a, JsFunctionValue b) => a == b,
            var (a, b) => ReferenceEquals(a, b),
        };
    }

    public static JsState Capture(IEnumerable<object?> roots)
    {
        var state = new JsState();
        Walk(roots, item =>
        {
            state._items.Add(item);
            return true;
        });
        return state;
    }

    /// <summary>Whether everything is as it was. Stops at the first difference.</summary>
    /// <param name="cost">How many values it looked at.</param>
    public bool IsNow(IEnumerable<object?> roots, out int cost)
    {
        var at = 0;
        var same = Walk(roots, item => at < _items.Count && _items[at++].IsSame(item));
        cost = at;
        return same && at == _items.Count;
    }

    private static bool Walk(IEnumerable<object?> roots, Func<Item, bool> tell)
    {
        var numbers = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        var waiting = new Queue<object>();
        foreach (var root in roots)
            if (!Tell(root)) return false;
        while (waiting.TryDequeue(out var next))
            if (!TellContents(next)) return false;
        return true;

        bool Tell(object? value)
        {
            if (!JsReach.IsContainer(value)) return tell(new Item(Kind.Value, value, 0));
            if (numbers.TryGetValue(value!, out var number)) return tell(new Item(Kind.Again, null, number));
            numbers.Add(value!, numbers.Count);
            waiting.Enqueue(value!);
            return tell(new Item(Kind.Object, value switch
            {
                JsClosure closure => closure.Code,
                JsRegExp regExp => regExp.Pattern,
                _ => value!.GetType(),
            }, 0));
        }

        bool TellContents(object container)
        {
            switch (container)
            {
                case JsScope scope:
                    return Tell(scope.Parent) && TellNamed(scope.Variables);
                case JsClosure closure:
                    return Tell(closure.Scope);
                case JsBoxedValue boxed:
                    return Tell(boxed.Value);
                case JsRegExp regExp:
                    return Tell(regExp.LastIndex);
                case JsDateValue date:
                    return Tell(date.Time);
                case JsPlainObject plain:
                    return TellNamed(plain);
                case JsArrayValue array:
                    if (!tell(new Item(Kind.Size, null, array.Count))) return false;
                    foreach (var value in array)
                        if (!Tell(value)) return false;
                    return array.Named == null || TellNamed(array.Named);
                default:
                    throw new InvalidOperationException($"No contents of {container.GetType().Name}");
            }
        }

        bool TellNamed(Dictionary<string, object?> named)
        {
            if (!tell(new Item(Kind.Size, null, named.Count))) return false;
            foreach (var (name, value) in named)
                if (!tell(new Item(Kind.Value, name, 0)) || !Tell(value)) return false;
            return true;
        }
    }
}

/// <summary>What a value leads to.</summary>
internal static class JsReach
{
    public static bool IsContainer(object? value) =>
        value is JsScope or JsClosure or JsBoxedValue or JsPlainObject or JsArrayValue or JsRegExp or JsDateValue;

    /// <summary>Every object <paramref name="start"/> leads to, itself included, without going into <paramref name="border"/>.</summary>
    public static HashSet<object> From(object? start, JsScope border)
    {
        var found = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var waiting = new Stack<object>();
        Meet(start);
        while (waiting.TryPop(out var next))
        {
            switch (next)
            {
                case JsScope scope:
                    Meet(scope.Parent);
                    foreach (var value in scope.Variables.Values) Meet(value);
                    break;
                case JsClosure closure:
                    Meet(closure.Scope);
                    break;
                case JsPlainObject plain:
                    foreach (var value in plain.Values) Meet(value);
                    break;
                case JsArrayValue array:
                    foreach (var value in array) Meet(value);
                    foreach (var value in array.Named?.Values ?? Enumerable.Empty<object?>()) Meet(value);
                    break;
            }
        }
        return found;

        void Meet(object? value)
        {
            if (IsContainer(value) && !ReferenceEquals(value, border) && found.Add(value!)) waiting.Push(value!);
        }
    }
}
