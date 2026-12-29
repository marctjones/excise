namespace Excise.XfaJavaScript;

/// <summary>The methods of a JavaScript array that take no function, and its indexes and length.</summary>
internal sealed class JsArrayMethods(JsConvert convert, JsBudget budget)
{
    public static bool Has(string name) => name is "concat" or "indexOf" or "join" or "lastIndexOf" or "pop" or "push"
        or "reverse" or "shift" or "slice" or "sort" or "splice" or "unshift" or "toString" or "valueOf";

    public object? Call(JsArrayValue array, string name, IReadOnlyList<object?> args)
    {
        object? Arg(int i) => i < args.Count ? args[i] : JsUndefined.Value;

        switch (name)
        {
            case "valueOf":
                return array;
            case "toString":
                return convert.Join(array, ",");
            case "join":
                return convert.Join(array, Arg(0) is JsUndefined ? "," : convert.ToText(Arg(0)));
            case "push":
                budget.ReserveObjects(args.Count);
                array.AddRange(args);
                return (double)array.Count;
            case "unshift":
                budget.ReserveObjects(args.Count);
                Moved(array);
                array.InsertRange(0, args);
                return (double)array.Count;
            case "pop":
                return RemoveAt(array, array.Count - 1);
            case "shift":
                Moved(array);
                return RemoveAt(array, 0);
            case "reverse":
                Moved(array);
                array.Reverse();
                return array;
            case "concat":
                return Concat(array, args);
            case "slice":
                {
                    var from = FromEnd(convert, Arg(0), array.Count, 0);
                    var to = Math.Max(from, FromEnd(convert, Arg(1), array.Count, array.Count));
                    budget.ReserveObjects(to - from + 1L);
                    return new JsArrayValue(array.GetRange(from, to - from));
                }
            case "splice":
                return Splice(array, args);
            case "indexOf":
                for (var i = FromEnd(convert, Arg(1), array.Count, 0); i < array.Count; i++)
                {
                    budget.Step();
                    if (JsConvert.StrictEquals(array[i], Arg(0))) return (double)i;
                }
                return -1d;
            case "lastIndexOf":
                {
                    var from = args.Count > 1 ? convert.ToWhole(args[1]) : array.Count - 1;
                    if (from < 0) from += array.Count;
                    for (var i = (int)Math.Clamp(from, -1, array.Count - 1); i >= 0; i--)
                    {
                        budget.Step();
                        if (JsConvert.StrictEquals(array[i], Arg(0))) return (double)i;
                    }
                    return -1d;
                }
            case "sort":
                return Sort(array, Arg(0));
            default:
                throw new JsRefuseException($"Array method '{name}'");
        }
    }

    public void SetLength(JsArrayValue array, object? value)
    {
        var length = convert.ToNumber(value);
        if (length < 0 || length != Math.Floor(length) || length > uint.MaxValue || double.IsNaN(length))
            throw JsThrownException.RangeError("Invalid array length");
        if (length < array.Count) array.RemoveRange((int)length, array.Count - (int)length);
        else Grow(array, (long)length);
    }

    public void SetAt(JsArrayValue array, uint index, object? value)
    {
        if (index >= array.Count) Grow(array, index + 1L);
        array[(int)index] = value;
    }

    /// <summary>True for a name such as <c>7</c>, but not <c>07</c>, <c>+7</c> or <c>-7</c>, which are ordinary names.</summary>
    public static bool IsIndex(string name, out uint index)
    {
        index = 0;
        if (name.Length is 0 or > 10 || (name[0] == '0' && name.Length > 1)) return false;
        ulong value = 0;
        foreach (var c in name)
        {
            if (!char.IsAsciiDigit(c)) return false;
            value = value * 10 + (ulong)(c - '0');
        }
        index = (uint)value;
        return value < uint.MaxValue;
    }

    /// <summary>A position that counts from the end when it is negative, kept inside <paramref name="length"/>.</summary>
    public static int FromEnd(JsConvert convert, object? value, int length, int whenMissing)
    {
        if (value is JsUndefined) return whenMissing;
        var n = convert.ToWhole(value);
        return (int)Math.Clamp(n < 0 ? n + length : n, 0, length);
    }

    private void Grow(JsArrayValue array, long length)
    {
        budget.ReserveObjects(length - array.Count);
        array.EnsureCapacity((int)length);
        while (array.Count < length) array.Add(JsUndefined.Value);
    }

    /// <summary>Count the work of moving every element, a step for each 256.</summary>
    private void Moved(JsArrayValue array)
    {
        for (var i = 0; i <= array.Count; i += 256) budget.Step();
    }

    private static object? RemoveAt(JsArrayValue array, int index)
    {
        if (array.Count == 0) return JsUndefined.Value;
        var value = array[index];
        array.RemoveAt(index);
        return value;
    }

    private JsArrayValue Concat(JsArrayValue array, IReadOnlyList<object?> args)
    {
        budget.ReserveObjects(array.Count + 1L);
        var result = new JsArrayValue(array);
        foreach (var arg in args)
        {
            budget.ReserveObjects(arg is JsArrayValue a ? a.Count : 1);
            if (arg is JsArrayValue more) result.AddRange(more);
            else result.Add(arg);
        }
        return result;
    }

    private JsArrayValue Splice(JsArrayValue array, IReadOnlyList<object?> args)
    {
        var from = args.Count == 0 ? 0 : FromEnd(convert, args[0], array.Count, 0);
        var remove = args.Count switch
        {
            0 => 0,
            1 => array.Count - from,
            _ => (int)Math.Clamp(convert.ToWhole(args[1]), 0, array.Count - from),
        };
        var added = args.Skip(2).ToList();
        budget.ReserveObjects(remove + added.Count + 1L);
        Moved(array);
        var removed = new JsArrayValue(array.GetRange(from, remove));
        array.RemoveRange(from, remove);
        array.InsertRange(from, added);
        return removed;
    }

    /// <summary>Sorts as text, as JavaScript does without a comparing function. <c>undefined</c> goes last.</summary>
    private JsArrayValue Sort(JsArrayValue array, object? comparer)
    {
        if (comparer is not JsUndefined) throw new JsRefuseException("sort with a function");
        var keyed = new List<(string Key, object? Value)>(array.Count);
        foreach (var value in array)
        {
            budget.Step();
            if (value is not JsUndefined) keyed.Add((convert.ToText(value), value));
        }
        var sorted = keyed.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Value).ToList();
        for (var i = 0; i < array.Count; i++)
            array[i] = i < sorted.Count ? sorted[i] : JsUndefined.Value;
        return array;
    }
}
