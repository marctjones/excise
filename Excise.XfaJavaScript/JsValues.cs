namespace Excise.XfaJavaScript;

/// <summary>A JavaScript error on its way to a <c>catch</c>, or out of the script.</summary>
internal sealed class JsThrownException(object? value) : Exception("throw")
{
    public object? Value { get; } = value;

    public static JsThrownException TypeError(string message) => new(new JsErrorValue("TypeError", message));
    public static JsThrownException RangeError(string message) => new(new JsErrorValue("RangeError", message));
    public static JsThrownException ReferenceError(string message) => new(new JsErrorValue("ReferenceError", message));

    /// <summary>The reason shown for an error nobody caught. Runs no script or host code.</summary>
    public string Describe() => Value switch
    {
        JsErrorValue error => error.Text,
        string s => "throw: " + s,
        double d => "throw: " + JsNumberText.Format(d),
        bool b => b ? "throw: true" : "throw: false",
        null => "throw: null",
        JsUndefined => "throw: undefined",
        _ => "throw: object",
    };
}

/// <summary>A script array. Holes read as <c>undefined</c>.</summary>
internal sealed class JsArrayValue : List<object?>
{
    /// <summary>What a script stored under names that are not indexes: <c>texts["title"] = "x"</c>.</summary>
    public Dictionary<string, object?>? Named { get; set; }

    /// <inheritdoc cref="JsScope.Kept"/>
    public bool Kept { get; set; }

    public JsArrayValue() { }
    public JsArrayValue(IEnumerable<object?> items) : base(items) { }
}

/// <summary>An object made with <c>{}</c> or <c>new Object()</c>.</summary>
internal class JsPlainObject : Dictionary<string, object?>
{
    public JsPlainObject() : base(StringComparer.Ordinal) { }

    /// <inheritdoc cref="JsScope.Kept"/>
    public bool Kept { get; set; }
}

/// <summary>
/// What <c>this</c> is in a function called without an object: the object that holds the script's own global names.
/// It has what the script put in it. Any other name could be one of the form's, so reading that ends the script.
/// </summary>
internal sealed class JsScriptGlobals : JsPlainObject;

/// <summary>An error made by the library or with <c>new Error()</c>.</summary>
internal sealed class JsErrorValue : JsPlainObject
{
    public JsErrorValue(string name, string message)
    {
        this["name"] = name;
        this["message"] = message;
    }

    /// <summary>What <c>toString</c> gives when both properties still hold text.</summary>
    public string Text => (this.GetValueOrDefault("name") as string, this.GetValueOrDefault("message") as string) switch
    {
        ({ Length: > 0 } name, { Length: > 0 } message) => $"{name}: {message}",
        ({ Length: > 0 } name, _) => name,
        (_, var message) => message ?? "Error",
    };
}

/// <summary>What <c>new String()</c>, <c>new Number()</c> and <c>new Boolean()</c> give: an object around a value.</summary>
internal sealed class JsBoxedValue(object value)
{
    public object Value { get; } = value;
}

/// <summary>
/// A function the library provides. <see cref="Owner"/> is empty for a global function such as
/// <c>parseInt</c>, and the type name for a member such as <c>String.fromCharCode</c>.
/// </summary>
internal sealed record JsFunctionValue(string Owner, string Name);

/// <summary>A pattern as a script holds it, with the place where the next search with the flag g starts.</summary>
internal sealed class JsRegExp(JsPattern pattern)
{
    public JsPattern Pattern { get; } = pattern;

    public double LastIndex { get; set; }

    /// <summary><see cref="LastIndex"/> when the running script began, in a library; null when the script made it.</summary>
    public double? KeptIndex { get; set; }

    public string Flags => (Pattern.Global ? "g" : "") + (Pattern.IgnoreCase ? "i" : "") + (Pattern.Multiline ? "m" : "");
}

/// <summary>The <c>Math</c> object.</summary>
internal sealed class JsMathObject
{
    public static readonly JsMathObject Value = new();
}
