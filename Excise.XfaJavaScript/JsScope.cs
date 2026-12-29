namespace Excise.XfaJavaScript;

/// <summary>The variables of a script, of one call of a function, or of a <c>catch</c>, inside those around it.</summary>
internal sealed class JsScope(JsScope? parent)
{
    public JsScope? Parent { get; } = parent;

    public Dictionary<string, object?> Variables { get; } = new(StringComparer.Ordinal);

    /// <summary>The library this code belongs to; null for the script itself.</summary>
    public JsLibrary? Library { get; init; } = parent?.Library;

    /// <summary>It was there when the running script began, in a library.</summary>
    public bool Kept { get; set; }

    public JsScope Outermost
    {
        get
        {
            var scope = this;
            while (scope.Parent != null) scope = scope.Parent;
            return scope;
        }
    }
}

/// <summary>A function of the script, with the variables it can see.</summary>
internal sealed class JsClosure(JsFunctionCode code, JsScope scope)
{
    public JsFunctionCode Code { get; } = code;
    public JsScope Scope { get; } = scope;
}
