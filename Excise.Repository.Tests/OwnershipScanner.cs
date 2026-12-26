using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Excise.Repository.Tests;

/// <summary>
/// Measures production C# for file, type and function length, partial-file spread,
/// and mixed feature-area ownership. It does not decide that a long one-job type
/// should be split.
/// </summary>
internal static class OwnershipScanner
{
    internal static readonly string[] ShippingProjects =
    [
        "Excise.Android", "Excise.App", "Excise.Avalonia", "Excise.Cli", "Excise.Core",
        "Excise.Desktop", "Excise.Native", "Excise.Pages", "Excise.Redaction", "Excise.Rendering",
    ];

    public static string FindCheckoutRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "excise.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException($"no excise.sln above {AppContext.BaseDirectory}");
    }

    public static List<(string Path, string Text)> ReadShippingSources(string root)
    {
        var files = new List<(string Path, string Text)>();
        foreach (var project in ShippingProjects)
        {
            var dir = Path.Combine(root, project);
            if (!Directory.Exists(dir)) continue;
            foreach (var absolute in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                if (IsBuildOutput(absolute) || IsGenerated(absolute)) continue;
                var relative = Path.GetRelativePath(root, absolute).Replace('\\', '/');
                files.Add((relative, File.ReadAllText(absolute)));
            }
        }

        files.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return files;
    }

    public static List<OwnershipFinding> Scan(IReadOnlyList<(string Path, string Text)> files)
    {
        var findings = new List<OwnershipFinding>();
        var types = new Dictionary<string, TypeMeasure>(StringComparer.Ordinal);

        foreach (var (path, text) in files)
        {
            var lineCount = CountPhysicalLines(text);
            if (lineCount > OwnershipThresholds.FileLines)
            {
                findings.Add(new OwnershipFinding(
                    FindingKind.FileLines,
                    $"file:{path}",
                    path,
                    lineCount,
                    OwnershipThresholds.FileLines,
                    "Long files are reported. A file that is still one job is not an automatic split."));
            }

            var tree = CSharpSyntaxTree.ParseText(text, path: path);
            var root = tree.GetCompilationUnitRoot();
            foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (type.Parent is TypeDeclarationSyntax) continue; // nested types are measured with their own declaration
                MeasureType(path, type, types);
            }

            foreach (var nested in root.DescendantNodes().OfType<TypeDeclarationSyntax>().Where(t => t.Parent is TypeDeclarationSyntax))
                MeasureType(path, nested, types);

            MeasureFunctions(path, root, findings);
        }

        foreach (var type in types.Values.OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            if (type.Lines > OwnershipThresholds.TypeLines)
            {
                findings.Add(new OwnershipFinding(
                    FindingKind.TypeLines,
                    $"type:{type.FullName}",
                    type.FullName,
                    type.Lines,
                    OwnershipThresholds.TypeLines,
                    $"{type.Files.Count} file(s): {string.Join(", ", type.Files.OrderBy(f => f, StringComparer.Ordinal))}"));
            }

            if (type.Files.Count >= OwnershipThresholds.PartialFiles)
            {
                findings.Add(new OwnershipFinding(
                    FindingKind.PartialFiles,
                    $"partials:{type.FullName}",
                    type.FullName,
                    type.Files.Count,
                    OwnershipThresholds.PartialFiles,
                    "Partial files help navigation. They are not separate ownership. Suffixes: "
                    + string.Join(", ", type.Suffixes.OrderBy(s => s, StringComparer.Ordinal))));
            }

            var suffixAreas = FeatureAreas.AreasIn(type.Suffixes);
            var large = type.Lines > OwnershipThresholds.TypeLines
                || type.Files.Count >= OwnershipThresholds.PartialFiles;
            var areas = new SortedSet<string>(suffixAreas, StringComparer.Ordinal);
            if (large)
            {
                foreach (var area in FeatureAreas.AreasIn(type.MemberNames))
                    areas.Add(area);
            }

            // Suffixes alone can show mixed ownership on a type split for navigation.
            // Member names count only once the type is already large, so a command-id
            // table or a settings bag is not treated as a god module.
            if (suffixAreas.Count >= OwnershipThresholds.MixedFeatureAreas
                || (large && areas.Count >= OwnershipThresholds.MixedFeatureAreas))
            {
                findings.Add(new OwnershipFinding(
                    FindingKind.MixedOwnership,
                    $"mixed:{type.FullName}",
                    type.FullName,
                    areas.Count,
                    OwnershipThresholds.MixedFeatureAreas,
                    "Recorded feature areas: " + string.Join(", ", areas)));
            }
        }

        findings.Sort((a, b) =>
        {
            var kind = a.Kind.CompareTo(b.Kind);
            return kind != 0 ? kind : string.CompareOrdinal(a.Key, b.Key);
        });
        return findings;
    }

    private static void MeasureType(string path, TypeDeclarationSyntax type, Dictionary<string, TypeMeasure> types)
    {
        var fullName = FullName(type);
        if (!types.TryGetValue(fullName, out var measure))
        {
            measure = new TypeMeasure(fullName);
            types[fullName] = measure;
        }

        var span = type.GetLocation().GetLineSpan();
        measure.Lines += span.EndLinePosition.Line - span.StartLinePosition.Line + 1;
        measure.Files.Add(path);
        measure.Suffixes.Add(PartialSuffix(path, type.Identifier.ValueText));

        foreach (var member in type.Members)
        {
            switch (member)
            {
                case MethodDeclarationSyntax method:
                    measure.MemberNames.Add(method.Identifier.ValueText);
                    break;
                case PropertyDeclarationSyntax property:
                    measure.MemberNames.Add(property.Identifier.ValueText);
                    break;
                case FieldDeclarationSyntax field:
                    foreach (var variable in field.Declaration.Variables)
                        measure.MemberNames.Add(variable.Identifier.ValueText);
                    break;
            }
        }
    }

    private static void MeasureFunctions(string path, CompilationUnitSyntax root, List<OwnershipFinding> findings)
    {
        foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
            AddFunction(path, method, method.Identifier.ValueText, findings);

        foreach (var ctor in root.DescendantNodes().OfType<ConstructorDeclarationSyntax>())
            AddFunction(path, ctor, ctor.Identifier.ValueText + ".ctor", findings);

        foreach (var local in root.DescendantNodes().OfType<LocalFunctionStatementSyntax>())
            AddFunction(path, local, local.Identifier.ValueText, findings);

        foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (type.ParameterList is null) continue;
            var lines = SpanLines(type);
            if (lines <= OwnershipThresholds.FunctionLines) continue;
            var name = type.Identifier.ValueText + ".ctor";
            findings.Add(FunctionFinding(path, FullName(type), name, StartLine(type), lines));
        }
    }

    private static void AddFunction(string path, SyntaxNode node, string name, List<OwnershipFinding> findings)
    {
        var lines = SpanLines(node);
        if (lines <= OwnershipThresholds.FunctionLines) return;
        var type = node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        var owner = type is null ? name : FullName(type);
        findings.Add(FunctionFinding(path, owner, name, StartLine(node), lines));
    }

    private static OwnershipFinding FunctionFinding(string path, string owner, string name, int start, int lines) =>
        new(
            FindingKind.FunctionLines,
            $"function:{path}:{owner}.{name}:{start}",
            $"{owner}.{name}",
            lines,
            OwnershipThresholds.FunctionLines,
            $"{path}:{start}");

    private static string FullName(TypeDeclarationSyntax type)
    {
        var names = type.AncestorsAndSelf().OfType<TypeDeclarationSyntax>()
            .Select(t => t.Identifier.ValueText)
            .Reverse();
        var ns = type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString();
        var typeName = string.Join(".", names);
        return string.IsNullOrEmpty(ns) ? typeName : ns + "." + typeName;
    }

    internal static string PartialSuffix(string path, string typeName)
    {
        var file = Path.GetFileName(path);
        if (file.EndsWith(".axaml.cs", StringComparison.Ordinal))
            file = file[..^".axaml.cs".Length];
        else if (file.EndsWith(".cs", StringComparison.Ordinal))
            file = file[..^3];

        if (file.Equals(typeName, StringComparison.Ordinal)) return "(root)";
        if (file.StartsWith(typeName + ".", StringComparison.Ordinal))
            return file[(typeName.Length + 1)..];
        return file;
    }

    private static int SpanLines(SyntaxNode node)
    {
        var span = node.GetLocation().GetLineSpan();
        return span.EndLinePosition.Line - span.StartLinePosition.Line + 1;
    }

    private static int StartLine(SyntaxNode node) =>
        node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    internal static int CountPhysicalLines(string text)
    {
        if (text.Length == 0) return 0;
        var lines = 1;
        foreach (var c in text)
        {
            if (c == '\n') lines++;
        }

        if (text[^1] == '\n') lines--;
        return lines;
    }

    private static bool IsBuildOutput(string absolute)
    {
        var sep = Path.DirectorySeparatorChar;
        return absolute.Contains($"{sep}bin{sep}", StringComparison.Ordinal)
            || absolute.Contains($"{sep}obj{sep}", StringComparison.Ordinal);
    }

    private static bool IsGenerated(string absolute) =>
        absolute.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
        || absolute.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase)
        || absolute.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase);

    private sealed class TypeMeasure(string fullName)
    {
        public string FullName { get; } = fullName;
        public int Lines { get; set; }
        public HashSet<string> Files { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Suffixes { get; } = new(StringComparer.Ordinal);
        public HashSet<string> MemberNames { get; } = new(StringComparer.Ordinal);
    }
}
