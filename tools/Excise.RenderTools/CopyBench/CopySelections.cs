using System.Text.RegularExpressions;

namespace Excise.RenderTools.CopyBench;

/// <summary>A partial selection of a source document, a line of <c>tests/copy-benchmark/selections.tsv</c> (#2768).</summary>
internal sealed record CopySelection(string Source, string Name, string Kind, string? Marker, string From, string To)
{
    /// <summary>The name of the selection of a whole document, which is not in the file.</summary>
    public const string All = "all";

    /// <returns>The index of the first and the last letter of the selection, its list marker included.</returns>
    /// <exception cref="InvalidDataException">An end is missing or occurs twice, or they are in the wrong order.</exception>
    public (int First, int Last) Find(string textWithoutSpaces)
    {
        var (first, last) = PhraseSpan.Find(textWithoutSpaces, From, To);
        if (Marker == null) return (first, last);
        // Chrome writes "a." for "(a)", and draws its bullets as shapes, so there a drag can only start at the words.
        var marker = Regex.Escape(Marker);
        var pattern = Marker == ListMark.Bullet || Marker.Contains('.') ? $"{marker}$" : $@"\(?{marker}[.)]$";
        return (first - Regex.Match(textWithoutSpaces[..first], pattern).Length, last);
    }

    /// <summary>
    /// The selection as a reader that copies plain text only gives it: that part of what it copied for the whole document.
    /// </summary>
    public string Cut(string text)
    {
        var letters = Enumerable.Range(0, text.Length).Where(i => !char.IsWhiteSpace(text[i])).ToList();
        var (first, last) = Find(string.Concat(letters.Select(i => text[i])));
        return text[letters[first]..(letters[last] + 1)];
    }

    public static IReadOnlyList<CopySelection> Read(string path) =>
        File.ReadLines(path)
            .Where(line => line.Length > 0 && line[0] != '#')
            .Select(line => line.Split('\t') is [var source, var name, var kind, var marker, var from, var to]
                ? new CopySelection(source, name, kind, marker == "-" ? null : marker, from, to)
                : throw new InvalidDataException($"{path}: expected six columns in \"{line}\"."))
            .ToList();
}

/// <summary>A copied file's name: which source, the program that made its PDF, and the selection.</summary>
internal sealed record CopyCase(string Source, string Program, string Selection)
{
    public string FileName => $"{Source}.{Program}.{Selection}";

    public static CopyCase Parse(string fileName) =>
        fileName.Split('.') is [var source, var program, var selection]
            ? new CopyCase(source, program, selection)
            : throw new InvalidDataException($"\"{fileName}\" is not named source.program.selection.");
}
