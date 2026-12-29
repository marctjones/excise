namespace Excise.XfaJavaScript;

/// <summary>
/// One object a script can reach. The library itself exposes no object that
/// touches a file, the network or the computer.
/// </summary>
/// <remarks>
/// <para>
/// Values cross this interface as <c>null</c>, <see cref="JsUndefined.Value"/>, <see cref="bool"/>,
/// <see cref="double"/>, <see cref="string"/> and <see cref="IJsObject"/>. A script array arrives as
/// an <see cref="IReadOnlyList{T}"/> of values and a script object as an
/// <see cref="IReadOnlyDictionary{TKey, TValue}"/>. A host may also return any .NET number.
/// </para>
/// <para>
/// Scripts compare objects by identity, so a host must return the same instance each time it is asked
/// for the same object. Otherwise <c>xfa.resolveNode("a") == xfa.resolveNode("a")</c> is false.
/// </para>
/// <para>An exception thrown by a host is not caught: it leaves <see cref="JsEngine.Run"/>.</para>
/// </remarks>
public interface IJsObject
{
    /// <summary>Read a property. False when the object has none of that name; the script reads <c>undefined</c>.</summary>
    bool TryGet(string name, out object? value);

    /// <summary>Write a property. False when the property cannot be written; the script gets a TypeError.</summary>
    bool TrySet(string name, object? value);

    /// <summary>
    /// Call a method, or the object itself when <paramref name="name"/> is empty. False when there is
    /// nothing to call; the script gets a TypeError. <c>valueOf</c> and <c>toString</c> are also asked for
    /// when a script uses the object as a number or a string, and may be left out. The result may be a
    /// <see cref="JsScriptCall"/>; the script then gets <c>undefined</c>.
    /// </summary>
    bool TryCall(string name, IReadOnlyList<object?> arguments, out object? result);

    /// <summary>
    /// Build an object with <c>new</c>. False when this value is not a constructor.
    /// The library never constructs a host type of its own.
    /// </summary>
    bool TryConstruct(IReadOnlyList<object?> arguments, out object? result)
    {
        result = null;
        return false;
    }
}

/// <summary>
/// Another script of the form that a call sets off, given as the call's result: it runs at once, inside the script
/// that called and within its limits. An error in it ends both.
/// </summary>
/// <param name="What">Which script it is, for the reason when it does not finish.</param>
/// <param name="Finished">Gets the value of its last expression statement.</param>
/// <param name="Left">Always called, finished or not.</param>
public sealed record JsScriptCall(JsProgram Program, IJsHost Host, string What, Action<object?>? Finished = null, Action? Left = null);

/// <summary>What the interpreter may ask of its surroundings for one script.</summary>
public interface IJsHost
{
    /// <summary>The object the script belongs to (<c>this</c>).</summary>
    object? This { get; }

    /// <summary>
    /// A global name such as <c>xfa</c>. False when it is not there. The script's own variables and the
    /// names the library provides, such as <c>Math</c>, come first.
    /// </summary>
    bool TryGetGlobal(string name, out object? value);

    /// <summary>
    /// Assign to a name the script never declared. False makes it a variable of this script run.
    /// </summary>
    bool TrySetGlobal(string name, object? value) => false;

    /// <summary>A global name used inside <paramref name="library"/>, which may see others than the script does.</summary>
    bool TryGetGlobal(string name, JsLibrary library, out object? value) => TryGetGlobal(name, out value);

    /// <summary>
    /// All that a script can read from the host and that this script can have changed, kept so that
    /// <see cref="IsInState"/> can compare it later. Null when the host cannot tell: a loop that uses the host is then
    /// ended by the other limits only.
    /// </summary>
    object? CaptureState() => null;

    /// <summary>Whether everything is exactly as it was when <see cref="CaptureState"/> gave <paramref name="state"/>.</summary>
    bool IsInState(object state) => false;
}

/// <summary>The JavaScript value <c>undefined</c>, which is not the same as <c>null</c>.</summary>
public sealed class JsUndefined
{
    /// <summary>The one instance.</summary>
    public static readonly JsUndefined Value = new();

    private JsUndefined() { }

    /// <inheritdoc/>
    public override string ToString() => "undefined";
}
