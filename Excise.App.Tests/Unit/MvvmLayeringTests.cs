using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using AwesomeAssertions;

namespace Excise.App.Tests.Unit;

/// <summary>
/// MVVM layering inside <c>Excise.App</c> (#2430). Project references already keep
/// Avalonia out of Core; these rules cover what they cannot see: a view model that
/// reaches for a control, input or storage API, and a service or model that reaches
/// into the views.
///
/// Dependencies are read by reflection over signatures, locals and IL operands, so a
/// <c>new Button()</c> inside a method body counts, and a lambda or async state machine
/// counts against the type that declares it. Compile-time constants are inlined by the
/// compiler and are invisible here; that is harmless, since a constant carries no UI.
/// Planted-defect check: a <c>Avalonia.Controls.Button</c> local in any view model, or
/// an <c>Excise.App.Views.AboutWindow</c> field in any non-host service, turns this red.
/// </summary>
public class MvvmLayeringTests
{
    private static readonly Assembly App = typeof(Excise.App.Services.PdfDocumentService).Assembly;

    /// <summary>
    /// Avalonia namespaces a view model must not touch. Media (brushes, colours) and
    /// the base <c>Avalonia</c> namespace (Point, Rect, Size) are plain values and allowed.
    /// </summary>
    private static readonly string[] ViewOnlyAvaloniaNamespaces =
    [
        "Avalonia.Controls",
        "Avalonia.Input",
        "Avalonia.Interactivity",
        "Avalonia.Platform.Storage",
        "Avalonia.Threading",
        "Avalonia.VisualTree",
        "Avalonia.Media.Imaging",
    ];

    /// <summary>
    /// Today's exceptions, each with the issue that removes it. The list can only shrink:
    /// an entry that no longer violates its rule fails <see cref="AllowList_HasNoStaleEntries"/>.
    /// </summary>
    private static readonly Dictionary<(string Rule, string Type), string> Allowed = new()
    {
        // Builds the Avalonia Bitmap the thumbnail sidebar binds to. See issue #2436.
        [(ViewModelRule, "Excise.App.ViewModels.ThumbnailSidebarSession")] = "#2436",
        // PrintAsync passes the host's Window to the print job as the dialog owner; printing
        // leaves the main view model in the main-window split. See issue #2381.
        [(ViewModelRule, "Excise.App.ViewModels.MainWindowViewModel")] = "#2381",
    };

    private const string ViewModelRule = "view models do not reference controls, input, storage, threading or imaging APIs, or the views";
    private const string ServiceRule = "services do not reference the views, except the host and printing adapters";
    private const string ModelRule = "models do not reference view models or controls";

    [Fact]
    public void ViewModels_DoNotReferenceViewTypes() =>
        AssertNoViolations(ViewModelRule);

    [Fact]
    public void Services_DoNotReferenceViews_ExceptHostAdapters() =>
        AssertNoViolations(ServiceRule);

    [Fact]
    public void Models_DoNotReferenceViewModelsOrControls() =>
        AssertNoViolations(ModelRule);

    [Fact]
    public void AllowList_HasNoStaleEntries()
    {
        var stale = Allowed.Keys
            .Where(key => !Violations(key.Rule).Any(v => v.Source == key.Type))
            .Select(key => $"{key.Type} ({Allowed[key]})");
        stale.Should().BeEmpty("an exception that is fixed comes off the list, so the list only shrinks");
    }

    /// <summary>The scanner itself must see a dependency that exists only in a method body.</summary>
    [Fact]
    public void Scanner_SeesTypesUsedOnlyInsideMethodBodies()
    {
        TypeDependencies.Of(typeof(BodyOnlyProbe)).Should().Contain(typeof(global::Avalonia.Controls.Button));
        TypeDependencies.Of(typeof(BodyOnlyProbe)).Should().Contain(typeof(global::Avalonia.Input.Key));
    }

    private sealed class BodyOnlyProbe
    {
        public static object Make() => Make(() => new global::Avalonia.Controls.Button());
        private static object Make(Func<object> factory) => factory();
        public static string Name(int k) => ((global::Avalonia.Input.Key)k).ToString();
    }

    private static void AssertNoViolations(string rule)
    {
        var found = Violations(rule)
            .Where(v => !Allowed.ContainsKey((rule, v.Source)))
            .Select(v => $"{v.Source} -> {v.Target}");
        found.Should().BeEmpty(rule);
    }

    private static IEnumerable<(string Source, string Target)> Violations(string rule)
    {
        foreach (var type in TopLevelTypes())
        {
            var ns = type.Namespace!;
            Func<Type, bool>? forbidden = rule switch
            {
                ViewModelRule when InNamespace(ns, "Excise.App.ViewModels") =>
                    d => InAnyNamespace(d, ViewOnlyAvaloniaNamespaces) || IsVisual(d) || InNamespace(d.Namespace, "Excise.App.Views"),
                ServiceRule when InNamespace(ns, "Excise.App.Services")
                                 && !InNamespace(ns, "Excise.App.Services.Host")
                                 && !InNamespace(ns, "Excise.App.Services.Printing") =>
                    d => InNamespace(d.Namespace, "Excise.App.Views"),
                ModelRule when InNamespace(ns, "Excise.App.Models") =>
                    d => InNamespace(d.Namespace, "Excise.App.ViewModels")
                         || InNamespace(d.Namespace, "Avalonia.Controls") || IsVisual(d),
                _ => null,
            };
            if (forbidden is null)
                continue;

            foreach (var dependency in TypeDependencies.Of(type).Where(forbidden).Select(d => d.FullName ?? d.Name).Distinct().Order(StringComparer.Ordinal))
                yield return (type.FullName!, dependency);
        }
    }

    private static IEnumerable<Type> TopLevelTypes() =>
        App.GetTypes().Where(t => !t.IsNested && t.Namespace is not null);

    private static bool IsVisual(Type type) => typeof(global::Avalonia.Visual).IsAssignableFrom(type);

    private static bool InAnyNamespace(Type type, IEnumerable<string> namespaces) =>
        namespaces.Any(ns => InNamespace(type.Namespace, ns));

    private static bool InNamespace(string? ns, string root) =>
        ns is not null && (ns == root || ns.StartsWith(root + ".", StringComparison.Ordinal));

    /// <summary>
    /// Every type a type (and its nested and compiler-generated types) names in its base
    /// types, members, signatures, locals and IL operands. Generic arguments and element
    /// types are expanded, so <c>List&lt;Button&gt;</c> reports <c>Button</c>.
    /// </summary>
    internal static class TypeDependencies
    {
        private const BindingFlags Declared =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        private static readonly (OpCode[] OneByte, OpCode[] TwoByte) OpCodeTable = BuildOpCodeTable();

        public static IReadOnlySet<Type> Of(Type type)
        {
            var found = new HashSet<Type>();
            Collect(type, found);
            return found;
        }

        private static void Collect(Type type, HashSet<Type> found)
        {
            Add(type.BaseType, found);
            foreach (var i in type.GetInterfaces())
                Add(i, found);
            foreach (var f in type.GetFields(Declared))
                Add(f.FieldType, found);
            foreach (var p in type.GetProperties(Declared))
                Add(p.PropertyType, found);
            foreach (var e in type.GetEvents(Declared))
                Add(e.EventHandlerType, found);
            foreach (var m in type.GetMethods(Declared))
            {
                Add(m.ReturnType, found);
                CollectMethod(type, m, found);
            }
            foreach (var c in type.GetConstructors(Declared))
                CollectMethod(type, c, found);
            foreach (var nested in type.GetNestedTypes(Declared))
                Collect(nested, found);
        }

        private static void CollectMethod(Type owner, MethodBase method, HashSet<Type> found)
        {
            foreach (var p in method.GetParameters())
                Add(p.ParameterType, found);
            var body = method.GetMethodBody();
            if (body is null)
                return;
            foreach (var local in body.LocalVariables)
                Add(local.LocalType, found);

            var il = body.GetILAsByteArray();
            if (il is null)
                return;
            var typeArgs = owner.IsGenericType ? owner.GetGenericArguments() : null;
            var methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
            foreach (var token in MemberTokens(il))
            {
                switch (owner.Module.ResolveMember(token, typeArgs, methodArgs))
                {
                    case Type t:
                        Add(t, found);
                        break;
                    case FieldInfo f:
                        Add(f.DeclaringType, found);
                        Add(f.FieldType, found);
                        break;
                    case MethodInfo m:
                        Add(m.DeclaringType, found);
                        Add(m.ReturnType, found);
                        foreach (var p in m.GetParameters())
                            Add(p.ParameterType, found);
                        foreach (var g in m.IsGenericMethod ? m.GetGenericArguments() : [])
                            Add(g, found);
                        break;
                    case ConstructorInfo c:
                        Add(c.DeclaringType, found);
                        foreach (var p in c.GetParameters())
                            Add(p.ParameterType, found);
                        break;
                }
            }
        }

        private static void Add(Type? type, HashSet<Type> found)
        {
            if (type is null || type.IsGenericParameter)
                return;
            if (type.HasElementType)
            {
                Add(type.GetElementType(), found);
                return;
            }
            if (type.IsGenericType)
            {
                foreach (var argument in type.GetGenericArguments())
                    Add(argument, found);
                type = type.GetGenericTypeDefinition();
            }
            found.Add(type);
        }

        /// <summary>The metadata tokens of every type, field, method and ldtoken operand in a method body.</summary>
        private static IEnumerable<int> MemberTokens(byte[] il)
        {
            var position = 0;
            while (position < il.Length)
            {
                var code = il[position++];
                var op = code == 0xFE ? OpCodeTable.TwoByte[il[position++]] : OpCodeTable.OneByte[code];
                switch (op.OperandType)
                {
                    case OperandType.InlineField:
                    case OperandType.InlineMethod:
                    case OperandType.InlineTok:
                    case OperandType.InlineType:
                        yield return BitConverter.ToInt32(il, position);
                        position += 4;
                        break;
                    case OperandType.InlineSwitch:
                        position += 4 + (4 * BitConverter.ToInt32(il, position));
                        break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR:
                        position += 8;
                        break;
                    case OperandType.InlineBrTarget:
                    case OperandType.InlineI:
                    case OperandType.InlineSig:
                    case OperandType.InlineString:
                    case OperandType.ShortInlineR:
                        position += 4;
                        break;
                    case OperandType.InlineVar:
                        position += 2;
                        break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar:
                        position += 1;
                        break;
                }
            }
        }

        private static (OpCode[] OneByte, OpCode[] TwoByte) BuildOpCodeTable()
        {
            var oneByte = new OpCode[0x100];
            var twoByte = new OpCode[0x100];
            foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var op = (OpCode)field.GetValue(null)!;
                var value = (ushort)op.Value;
                if (op.Size == 1)
                    oneByte[value] = op;
                else
                    twoByte[value & 0xFF] = op;
            }
            return (oneByte, twoByte);
        }
    }
}
