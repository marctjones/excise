using System.Collections.Immutable;

namespace Excise.XfaJavaScript;

/// <summary>
/// A script whose functions and variables others use by its name, as <c>Utils.hide(this)</c> does. A host gives it
/// as the value of that name. It is read once and started when first used.
/// </summary>
/// <remarks>
/// Text, numbers and the like that a finished script leaves in its variables are there for the next one. An object or a list
/// that a script changed is not: a later script that needs it is stopped. What a script that did not finish
/// left is forgotten. Not for use by two scripts at the same time.
/// </remarks>
public sealed class JsLibrary
{
    private JsLibrary(string name) => Name = name;

    /// <summary>The name others use.</summary>
    public string Name { get; }

    /// <summary>The value of a variable whose real one was not kept.</summary>
    internal static readonly object Forgotten = new();

    internal JsScript? Script { get; private init; }

    /// <summary>Why nothing of it can be used, or null.</summary>
    internal string? Broken { get; set; }

    /// <summary>Its variables as they are when nothing has changed them, or null when it has to be started again.</summary>
    internal JsScope? Ready { get; set; }

    /// <summary>The variables that differ from what starting it gives. Null until it was first started.</summary>
    internal ImmutableDictionary<string, object?>? Memory { get; set; }

    /// <summary>Read <paramref name="source"/>. One that cannot be read stops each script that uses it, with the reason.</summary>
    public static JsLibrary Read(string name, string source, JsLimits? limits = null) =>
        JsEngine.TryParse(source, limits ?? new JsLimits(), name, out var script) is { } reason
            ? new JsLibrary(name) { Broken = reason }
            : new JsLibrary(name) { Script = script };

    /// <summary>The same script with the same memory; what happens to one from here on does not touch the other.</summary>
    public JsLibrary Copy() => new(Name) { Script = Script, Broken = Broken, Memory = Memory };

    /// <summary>The same script as if nothing had used it yet.</summary>
    public JsLibrary Fresh() => Script == null ? new(Name) { Broken = Broken } : new(Name) { Script = Script };

    /// <summary>What it remembers now, for <see cref="Restore"/>.</summary>
    public object? Remembered => Memory;

    /// <summary>Go back to what it remembered.</summary>
    public void Restore(object? remembered)
    {
        if (ReferenceEquals(remembered, Memory)) return;
        Memory = (ImmutableDictionary<string, object?>?)remembered;
        Ready = null;
    }
}
