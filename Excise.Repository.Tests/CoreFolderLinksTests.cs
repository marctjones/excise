using System.Text.RegularExpressions;
using ArchUnitNET.Domain;
using ArchUnitNET.Loader;
using AwesomeAssertions;
using Excise.Core.Document;

namespace Excise.Repository.Tests;

/// <summary>
/// Holds the links between the folders of Excise.Core while it is being split. 19 of them refer to each
/// other in one circle, so ArchUnitNET's own "free of cycles" rule can't pass, and its frozen form still
/// passes when a new link joins that circle. This test compares every link with <c>CoreFolderLinks.txt</c>.
/// </summary>
/// <remarks>
/// A type belongs to the folder its source file is in, because files move between folders and keep their
/// namespaces. A generated type belongs to the folder that its namespace names.
/// ArchUnitNET reads the compiled code, where constants, <c>nameof</c>, enum values and the exception type of
/// a <c>catch</c> leave no trace.
/// </remarks>
public partial class CoreFolderLinksTests
{
    private const string ListName = "CoreFolderLinks.txt";

    [Fact]
    public void Core_folders_refer_to_each_other_only_as_listed()
    {
        var examples = Links();
        var listed = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, ListName));

        var added = examples.Where(link => !listed.Contains(link.Key)).Select(link => $"{link.Key} ({link.Value})");
        string.Join("\n", added).Should().BeEmpty($"a folder of Excise.Core gets no new link to another by accident; {ListName} has today's links");
        string.Join("\n", listed.Except(examples.Keys)).Should().BeEmpty($"a link that is gone comes off {ListName}, so that it can't return");
    }

    /// <summary>Each link between two folders, with one pair of types that makes it.</summary>
    private static SortedDictionary<string, string> Links()
    {
        var core = new ArchLoader().LoadAssembly(typeof(PdfDocument).Assembly).Build();
        var folders = Folders();
        var own = core.Types.Select(type => type.FullName).ToHashSet(StringComparer.Ordinal);
        var links = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var type in core.Types)
        {
            if (FolderOf(type, folders) is not { } from)
                continue;
            foreach (var target in type.Dependencies.Select(dependency => dependency.Target).Where(target => own.Contains(target.FullName)))
            {
                if (FolderOf(target, folders) is { } to && to != from)
                    links.TryAdd($"{from} -> {to}", $"{type.FullName} uses {target.FullName}");
            }
        }
        return links;
    }

    /// <summary>The folder below <c>Excise.Core</c> of each type, by its full name without type parameters.</summary>
    private static Dictionary<string, string> Folders()
    {
        var core = Path.Combine(
            TestRepoLayout.LocalCheckoutRoot ?? throw new InvalidOperationException("repository root unavailable"),
            "Excise.Core");
        var folders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var folder in Directory.GetDirectories(core).Where(path => Path.GetFileName(path) is not ("bin" or "obj")))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(file);
                var space = NamespaceLine().Match(text).Groups[1].Value;
                foreach (Match declared in TopLevelType().Matches(text))
                    folders.TryAdd($"{space}.{declared.Groups[1].Value}", Path.GetFileName(folder));
            }
        }
        return folders;
    }

    private static string? FolderOf(IType type, Dictionary<string, string> folders) =>
        folders.GetValueOrDefault(type.FullName.Split('+', '`', '<')[0])
        ?? (type.Namespace?.FullName.Split('.') is ["Excise", "Core", var folder, ..] ? folder : null);

    [GeneratedRegex(@"^namespace ([\w.]+);", RegexOptions.Multiline)]
    private static partial Regex NamespaceLine();

    /// <summary>A type declared at the start of a line, which is where a file-scoped namespace puts it.</summary>
    [GeneratedRegex(@"^(?:[a-z]+ )*(?:class|struct|interface|enum|record(?: struct| class)?|delegate [\w.<>?\[\], ]+?) (\w+)", RegexOptions.Multiline)]
    private static partial Regex TopLevelType();
}
