namespace Excise.JavaScript;

/// <summary>
/// One object a script can reach. The library itself exposes no object that
/// touches a file, the network or the computer.
/// </summary>
public interface IJsObject
{
    /// <summary>Read a property. False when the object has none of that name.</summary>
    bool TryGet(string name, out object? value);

    /// <summary>Write a property. False when the property cannot be written.</summary>
    bool TrySet(string name, object? value);

    /// <summary>Call a method. False when the object has no such method.</summary>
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

/// <summary>What the interpreter may ask of its surroundings for one script.</summary>
public interface IJsHost
{
    /// <summary>The object the script belongs to (<c>this</c>).</summary>
    object? This { get; }

    /// <summary>A global name such as <c>xfa</c> or <c>app</c>. False when it is not there.</summary>
    bool TryGetGlobal(string name, out object? value);
}
