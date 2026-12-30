using System.Collections.Concurrent;
using Excise.XfaJavaScript;

namespace Excise.Core.Xfa;

/// <summary>
/// The form's own JavaScript functions and variables (#2878): each <c>variables</c> element's <c>script</c>, by where it
/// is in the form. They last as long as the form is open: a value one script leaves is there for the next one, and
/// for those a later entry sets off. A saved form starts with fresh ones, as it does in Acrobat.
/// </summary>
internal sealed class XfaLibraries
{
    private readonly Dictionary<string, (string Source, JsLibrary Library)> _libraries;

    /// <summary>The form's other scripts by their text: a repeated row has the same ones each time. Shared by all copies.</summary>
    private readonly ConcurrentDictionary<string, JsProgram> _programs;

    /// <summary>What scripts wrote to the form's other variables (texts and numbers), by place; one that isn't here is as the form was made.</summary>
    private readonly Dictionary<string, string> _variables = new(StringComparer.Ordinal);

    private readonly System.Runtime.CompilerServices.StrongBox<IReadOnlySet<string>?> _ownNames;

    public XfaLibraries()
    {
        _ownNames = new();
        _libraries = new(StringComparer.Ordinal);
        _programs = new(StringComparer.Ordinal);
    }

    private XfaLibraries(XfaLibraries other, bool fresh)
    {
        _libraries = new(StringComparer.Ordinal);
        foreach (var (key, (source, library)) in other._libraries)
            _libraries.Add(key, (source, fresh ? library.Fresh() : library.Copy()));
        _programs = other._programs;
        _ownNames = other._ownNames;
        if (!fresh)
            _variables = new(other._variables, StringComparer.Ordinal);
        HasOpened = other.HasOpened;
    }

    /// <summary>The scripts of the form's opening have run with these.</summary>
    public bool HasOpened { get; set; }

    /// <summary>The same as they are now, for work that may be dropped, or to go back to.</summary>
    public XfaLibraries Copy() => new(this, fresh: false);

    /// <summary>The same as they were before any script ran. Each layout runs the opening scripts again, and those must not see what came later.</summary>
    public XfaLibraries Fresh() => new(this, fresh: true);

    /// <summary>What a script last wrote to a variable; null when none did.</summary>
    public string? Variable(string place) => _variables.GetValueOrDefault(place);

    /// <param name="value">Null for the value the form was made with.</param>
    public void SetVariable(string place, string? value)
    {
        if (value == null)
            _variables.Remove(place);
        else
            _variables[place] = value;
    }

    /// <summary>The names of <see cref="XfaOwnValues.NamesSetIn"/>.</summary>
    public IReadOnlySet<string> OwnNames(System.Xml.Linq.XElement template) => _ownNames.Value ??= XfaOwnValues.NamesSetIn(template);

    public JsProgram Program(string source) => _programs.GetOrAdd(source, static s => JsProgram.Read(s));

    public JsLibrary Get(string place, string name, string source)
    {
        if (_libraries.TryGetValue(place, out var known) && known.Source == source)
            return known.Library;
        var library = JsLibrary.Read(name, source);
        _libraries[place] = (source, library);
        return library;
    }
}
