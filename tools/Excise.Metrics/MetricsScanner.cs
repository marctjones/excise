using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Excise.Metrics;

/// <summary>
/// Measures production C# with Roslyn syntax. The official
/// <c>Microsoft.CodeAnalysis.Metrics</c> package reports maintainability,
/// cyclomatic complexity, coupling, and lines, and it has no public API.
/// Nesting depth, parameter count, and Halstead measures are not in that
/// report, so this scanner computes every measure the repository lists.
/// Maintainability uses Visual Studio's published formula.
/// </summary>
internal static class MetricsScanner
{
    internal static readonly string[] ShippingProjects =
    [
        "Excise.Android", "Excise.App", "Excise.Avalonia", "Excise.Cli", "Excise.Core",
        "Excise.Desktop", "Excise.Native", "Excise.Pages", "Excise.Redaction", "Excise.Rendering",
        "Excise.Commands", "Excise.Signatures", "Excise.Interchange", "Excise.Validation", "Excise.Authoring",
        "Excise.Assembly", "Excise.HiddenContent", "Excise.Unredact", "Excise.Safety",
        "Excise.Objects", "Excise.Fonts", "Excise.Content", "Excise.Xfa",
        "Excise.Drawing", "Excise.Annotations", "Excise.Forms", "Excise.Attachments",
    ];

    private static readonly HashSet<string> PredefinedTypes = new(StringComparer.Ordinal)
    {
        "bool", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong",
        "nint", "nuint", "float", "double", "decimal", "char", "string", "object",
        "void", "dynamic", "var",
    };

    public static string FindCheckoutRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "excise.sln")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }

        throw new InvalidOperationException("no excise.sln above the current directory or the tool output");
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

    public static MetricsSnapshot ScanShipping(string root) => Scan(ReadShippingSources(root));

    public static MetricsSnapshot Scan(IReadOnlyList<(string Path, string Text)> files)
    {
        var functions = new List<MeasuredFunction>();
        var typeParts = new Dictionary<string, TypeAccumulator>(StringComparer.Ordinal);
        var modules = new Dictionary<string, ModuleAccumulator>(StringComparer.Ordinal);

        foreach (var (path, text) in files)
        {
            var moduleName = ModuleName(path);
            if (!modules.TryGetValue(moduleName, out var module))
            {
                module = new ModuleAccumulator(moduleName);
                modules[moduleName] = module;
            }

            module.Lines += CountPhysicalLines(text);
            var tree = CSharpSyntaxTree.ParseText(text, path: path);
            var root = tree.GetCompilationUnitRoot();
            module.AddTokens(root);

            foreach (var function in EnumerateFunctions(root))
            {
                var measured = MeasureFunction(path, function);
                functions.Add(measured);
                module.Add(measured);
            }

            foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                var fullName = FullName(type);
                if (!typeParts.TryGetValue(fullName, out var part))
                {
                    part = new TypeAccumulator(fullName);
                    typeParts[fullName] = part;
                }

                part.Add(path, type);
            }
        }

        var functionRows = functions
            .Select(f => f.Row)
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ThenBy(f => f.Location, StringComparer.Ordinal)
            .ToList();

        var byOwner = functions
            .GroupBy(f => f.Owner, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var types = typeParts.Values
            .Select(t => t.ToRow(byOwner.GetValueOrDefault(t.FullName) ?? []))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();
        var moduleRows = modules.Values
            .Select(m => m.ToRow())
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ToList();

        return new MetricsSnapshot(functionRows, types, moduleRows);
    }

    private static MeasuredFunction MeasureFunction(string path, FunctionSite function)
    {
        var lines = SpanLines(function.Node);
        var cyclomatic = CyclomaticComplexity(function.Node);
        var nesting = NestingDepth(function.Node);
        var parameters = ParameterCount(function.Node);
        var outside = OutsideTypeNames(function.Node, function.OwnerSimpleName);
        var halstead = Halstead(function.Node);
        var maintainability = Maintainability.Index(halstead.Volume, cyclomatic, lines);
        var start = StartLine(function.Node);
        var row = new MetricRow(
            "function",
            function.DisplayName,
            $"{path}:{start}",
            lines,
            cyclomatic,
            nesting,
            parameters,
            outside.Count,
            halstead,
            maintainability);
        return new MeasuredFunction(function.Owner, row, outside);
    }

    private static IEnumerable<FunctionSite> EnumerateFunctions(CompilationUnitSyntax root)
    {
        foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
            yield return FunctionSite.For(method, method.Identifier.ValueText);

        foreach (var ctor in root.DescendantNodes().OfType<ConstructorDeclarationSyntax>())
            yield return FunctionSite.For(ctor, "ctor");

        foreach (var dtor in root.DescendantNodes().OfType<DestructorDeclarationSyntax>())
            yield return FunctionSite.For(dtor, "Finalize");

        foreach (var op in root.DescendantNodes().OfType<OperatorDeclarationSyntax>())
            yield return FunctionSite.For(op, "operator " + op.OperatorToken.ValueText);

        foreach (var conv in root.DescendantNodes().OfType<ConversionOperatorDeclarationSyntax>())
            yield return FunctionSite.For(conv, "operator " + conv.Type);

        foreach (var accessor in root.DescendantNodes().OfType<AccessorDeclarationSyntax>())
        {
            if (accessor.Body is null && accessor.ExpressionBody is null) continue;
            var owner = accessor.Parent?.Parent;
            var ownerName = owner switch
            {
                PropertyDeclarationSyntax property => property.Identifier.ValueText,
                IndexerDeclarationSyntax => "this[]",
                EventDeclarationSyntax ev => ev.Identifier.ValueText,
                _ => "accessor",
            };
            yield return FunctionSite.For(accessor, ownerName + "." + accessor.Keyword.ValueText);
        }

        foreach (var local in root.DescendantNodes().OfType<LocalFunctionStatementSyntax>())
            yield return FunctionSite.For(local, local.Identifier.ValueText);

        foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (type.ParameterList is null) continue;
            yield return FunctionSite.For(type.ParameterList, "ctor");
        }
    }

    private static bool SkipNested(SyntaxNode node) =>
        node is LocalFunctionStatementSyntax or TypeDeclarationSyntax;

    private static int CyclomaticComplexity(SyntaxNode function)
    {
        var complexity = 1;
        foreach (var node in function.DescendantNodes(n => n == function || !SkipNested(n)))
        {
            switch (node)
            {
                case IfStatementSyntax:
                case WhileStatementSyntax:
                case DoStatementSyntax:
                case ForStatementSyntax:
                case ForEachStatementSyntax:
                case ForEachVariableStatementSyntax:
                case CatchClauseSyntax:
                case ConditionalExpressionSyntax:
                case CaseSwitchLabelSyntax:
                case CasePatternSwitchLabelSyntax:
                case SwitchExpressionArmSyntax:
                case BinaryPatternSyntax:
                case ConditionalAccessExpressionSyntax:
                    complexity++;
                    break;
                case BinaryExpressionSyntax binary when
                    binary.IsKind(SyntaxKind.LogicalAndExpression)
                    || binary.IsKind(SyntaxKind.LogicalOrExpression)
                    || binary.IsKind(SyntaxKind.CoalesceExpression):
                    complexity++;
                    break;
            }
        }

        return complexity;
    }

    private static int NestingDepth(SyntaxNode function)
    {
        var max = 0;
        Walk(function, 0);
        return max;

        void Walk(SyntaxNode node, int depth)
        {
            foreach (var child in node.ChildNodes())
            {
                if (SkipNested(child)) continue;
                var next = IsNestingConstruct(child) ? depth + 1 : depth;
                if (next > max) max = next;
                Walk(child, next);
            }
        }
    }

    private static bool IsNestingConstruct(SyntaxNode node) =>
        node is IfStatementSyntax
            or ElseClauseSyntax
            or WhileStatementSyntax
            or DoStatementSyntax
            or ForStatementSyntax
            or ForEachStatementSyntax
            or ForEachVariableStatementSyntax
            or SwitchStatementSyntax
            or SwitchExpressionSyntax
            or TryStatementSyntax
            or CatchClauseSyntax
            or UsingStatementSyntax
            or LockStatementSyntax
            or FixedStatementSyntax
            or ConditionalExpressionSyntax;

    private static int ParameterCount(SyntaxNode node) =>
        node switch
        {
            BaseMethodDeclarationSyntax method => method.ParameterList.Parameters.Count,
            LocalFunctionStatementSyntax local => local.ParameterList.Parameters.Count,
            ParameterListSyntax list => list.Parameters.Count,
            TypeDeclarationSyntax type => type.ParameterList?.Parameters.Count ?? 0,
            AccessorDeclarationSyntax accessor => accessor.Parent?.Parent is IndexerDeclarationSyntax indexer
                ? indexer.ParameterList.Parameters.Count
                : 0,
            _ => 0,
        };

    internal static HashSet<string> OutsideTypeNames(SyntaxNode node, string ownerSimpleName)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var descendant in node.DescendantNodesAndSelf(n => n == node || !SkipNested(n)))
        {
            switch (descendant)
            {
                case TypeSyntax type:
                    AddType(names, type, ownerSimpleName);
                    break;
                case MemberAccessExpressionSyntax member when member.Expression is IdentifierNameSyntax identifier:
                    AddName(names, identifier.Identifier.ValueText, ownerSimpleName);
                    break;
            }
        }

        names.Remove(ownerSimpleName);
        return names;
    }

    private static void AddType(HashSet<string> names, TypeSyntax type, string ownerSimpleName)
    {
        switch (type)
        {
            case PredefinedTypeSyntax:
                return;
            case NullableTypeSyntax nullable:
                AddType(names, nullable.ElementType, ownerSimpleName);
                return;
            case ArrayTypeSyntax array:
                AddType(names, array.ElementType, ownerSimpleName);
                return;
            case PointerTypeSyntax pointer:
                AddType(names, pointer.ElementType, ownerSimpleName);
                return;
            case RefTypeSyntax re:
                AddType(names, re.Type, ownerSimpleName);
                return;
            case ScopedTypeSyntax scoped:
                AddType(names, scoped.Type, ownerSimpleName);
                return;
            case QualifiedNameSyntax qualified:
                AddType(names, qualified.Right, ownerSimpleName);
                return;
            case AliasQualifiedNameSyntax alias:
                AddType(names, alias.Name, ownerSimpleName);
                return;
            case GenericNameSyntax generic:
                AddName(names, generic.Identifier.ValueText, ownerSimpleName);
                foreach (var argument in generic.TypeArgumentList.Arguments)
                    AddType(names, argument, ownerSimpleName);
                return;
            case IdentifierNameSyntax identifier:
                AddName(names, identifier.Identifier.ValueText, ownerSimpleName);
                return;
        }
    }

    private static void AddName(HashSet<string> names, string name, string ownerSimpleName)
    {
        if (name.Length == 0 || PredefinedTypes.Contains(name) || name == ownerSimpleName) return;
        if (!char.IsUpper(name[0])) return;
        names.Add(name);
    }

    private static HalsteadMetrics Halstead(SyntaxNode node) =>
        HalsteadCounter.Count(node.DescendantTokens(n => n == node || !SkipNested(n)));

    private static string FullName(TypeDeclarationSyntax type)
    {
        var names = type.AncestorsAndSelf().OfType<TypeDeclarationSyntax>()
            .Select(t => t.Identifier.ValueText)
            .Reverse();
        var ns = type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString();
        var typeName = string.Join(".", names);
        return string.IsNullOrEmpty(ns) ? typeName : ns + "." + typeName;
    }

    private static string ModuleName(string path)
    {
        var slash = path.IndexOf('/');
        return slash < 0 ? path : path[..slash];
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

    private readonly record struct FunctionSite(SyntaxNode Node, string DisplayName, string Owner, string OwnerSimpleName)
    {
        public static FunctionSite For(SyntaxNode node, string name)
        {
            var type = node as TypeDeclarationSyntax
                ?? node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
            var owner = type is null ? name : FullName(type);
            var simple = type?.Identifier.ValueText ?? name;
            var display = type is null ? name : owner + "." + name;
            return new FunctionSite(node, display, owner, simple);
        }
    }

    private sealed record MeasuredFunction(string Owner, MetricRow Row, HashSet<string> Outside);

    private sealed class TypeAccumulator(string fullName)
    {
        private readonly HashSet<string> _files = new(StringComparer.Ordinal);
        private readonly HashSet<string> _outside = new(StringComparer.Ordinal);
        private readonly HalsteadCounter _halstead = new();
        private int _lines;

        public string FullName { get; } = fullName;

        public void Add(string path, TypeDeclarationSyntax type)
        {
            _files.Add(path);
            _lines += SpanLines(type);
            var simple = type.Identifier.ValueText;
            if (type.BaseList is not null)
            {
                foreach (var baseType in type.BaseList.Types)
                    AddType(_outside, baseType.Type, simple);
            }

            foreach (var name in OutsideTypeNames(type, simple))
                _outside.Add(name);

            _halstead.Add(type.DescendantTokens(n => n == type || n is not TypeDeclarationSyntax));
        }

        public MetricRow ToRow(List<MeasuredFunction> functions)
        {
            var cyclomatic = functions.Count == 0 ? 1 : functions.Sum(f => f.Row.CyclomaticComplexity);
            var nesting = functions.Count == 0 ? 0 : functions.Max(f => f.Row.NestingDepth);
            var parameters = functions.Count == 0 ? 0 : functions.Max(f => f.Row.ParameterCount);
            foreach (var function in functions)
            {
                foreach (var name in function.Outside)
                    _outside.Add(name);
            }

            var halstead = _halstead.ToMetrics();
            return new MetricRow(
                "type",
                FullName,
                string.Join(", ", _files.OrderBy(f => f, StringComparer.Ordinal)),
                _lines,
                cyclomatic,
                nesting,
                parameters,
                _outside.Count,
                halstead,
                Maintainability.Index(halstead.Volume, cyclomatic, _lines));
        }
    }

    private sealed class ModuleAccumulator(string name)
    {
        private readonly HashSet<string> _outside = new(StringComparer.Ordinal);
        private readonly HalsteadCounter _halstead = new();
        public int Lines { get; set; }
        private int _cyclomatic;
        private int _nesting;
        private int _parameters;

        public void AddTokens(CompilationUnitSyntax root) => _halstead.Add(root.DescendantTokens());

        public void Add(MeasuredFunction function)
        {
            _cyclomatic += function.Row.CyclomaticComplexity;
            _nesting = Math.Max(_nesting, function.Row.NestingDepth);
            _parameters = Math.Max(_parameters, function.Row.ParameterCount);
            foreach (var type in function.Outside)
                _outside.Add(type);
        }

        public MetricRow ToRow()
        {
            var halstead = _halstead.ToMetrics();
            var cyclomatic = Math.Max(_cyclomatic, 1);
            return new MetricRow(
                "module",
                name,
                name,
                Lines,
                cyclomatic,
                _nesting,
                _parameters,
                _outside.Count,
                halstead,
                Maintainability.Index(halstead.Volume, cyclomatic, Lines));
        }
    }

    private sealed class HalsteadCounter
    {
        private readonly HashSet<string> _operators = new(StringComparer.Ordinal);
        private readonly HashSet<string> _operands = new(StringComparer.Ordinal);
        private int _totalOperators;
        private int _totalOperands;

        public static HalsteadMetrics Count(IEnumerable<SyntaxToken> tokens)
        {
            var counter = new HalsteadCounter();
            counter.Add(tokens);
            return counter.ToMetrics();
        }

        public void Add(IEnumerable<SyntaxToken> tokens)
        {
            foreach (var token in tokens)
            {
                if (token.IsKind(SyntaxKind.None) || token.IsKind(SyntaxKind.EndOfFileToken))
                    continue;
                if (IsOperand(token))
                {
                    _totalOperands++;
                    _operands.Add(token.ValueText);
                }
                else
                {
                    _totalOperators++;
                    _operators.Add(token.Kind().ToString());
                }
            }
        }

        public HalsteadMetrics ToMetrics() =>
            new(_operators.Count, _operands.Count, _totalOperators, _totalOperands);

        private static bool IsOperand(SyntaxToken token) =>
            token.IsKind(SyntaxKind.IdentifierToken)
            || token.IsKind(SyntaxKind.NumericLiteralToken)
            || token.IsKind(SyntaxKind.StringLiteralToken)
            || token.IsKind(SyntaxKind.CharacterLiteralToken)
            || token.IsKind(SyntaxKind.InterpolatedStringTextToken)
            || token.IsKind(SyntaxKind.SingleLineRawStringLiteralToken)
            || token.IsKind(SyntaxKind.MultiLineRawStringLiteralToken)
            || token.IsKind(SyntaxKind.Utf8StringLiteralToken)
            || token.IsKind(SyntaxKind.Utf8SingleLineRawStringLiteralToken)
            || token.IsKind(SyntaxKind.Utf8MultiLineRawStringLiteralToken);
    }
}
