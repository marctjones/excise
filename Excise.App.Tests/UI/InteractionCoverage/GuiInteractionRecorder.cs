using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;

namespace Excise.App.Tests.UI.InteractionCoverage;

/// <summary>
/// Records which interactive elements this assembly's tests actually drive with
/// a SYNTHETIC POINTER OR KEY EVENT — the NUMERATOR of GUI interaction coverage.
///
/// <para><b>Why this and not a registry.</b> The obvious way to answer "which
/// GUI elements have automated mouse/keyboard coverage" is a hand-written table
/// mapping element to test. Such a table is a self-declaration: it goes stale
/// silently, and nothing stops a row claiming coverage that a refactor deleted.
/// This records the events as they are raised, so an element cannot enter the
/// numerator without a test having genuinely raised input at it.</para>
///
/// <para><b>Why it excludes command invocation, deliberately.</b>
/// <c>GuiClickSafetySweepTests</c> reaches 61 commands by calling
/// <c>Command.Execute(parameter)</c>. That is valuable — it is what proves no
/// menu item explodes — but it is not a click: it cannot fail when the control
/// is collapsed, disabled by a broken binding, positioned off-screen, covered by
/// another element, or bound to nothing at all (a null Command is
/// <c>continue</c>d past, silently). Those are exactly the defects a real
/// pointer event catches and command execution cannot, so the two are counted
/// separately rather than pooled.</para>

/// </summary>
public static class GuiInteractionRecorder
{
    private static readonly ConcurrentDictionary<string, byte> Observed = new(StringComparer.Ordinal);
    private static readonly object InstallLock = new();
    private static bool _installed;

    /// <summary>
    /// Subscribe to the routed input events for the whole process. Called from
    /// <c>TestAppBuilder.BuildAvaloniaApp().AfterSetup(...)</c>, which every
    /// <c>[FixedAvaloniaFact]</c> in the assembly goes through, so no individual
    /// test has to opt in — an opt-in would under-report by exactly the tests
    /// whose authors did not know the gate existed.
    /// </summary>
    public static void Install()
    {
        lock (InstallLock)
        {
            if (_installed) return;
            _installed = true;
        }

        InputElement.PointerPressedEvent.Raised.Subscribe(
            new AnonymousObserver<(object, RoutedEventArgs)>(t => Record(t.Item2, "pointer")));
        InputElement.PointerReleasedEvent.Raised.Subscribe(
            new AnonymousObserver<(object, RoutedEventArgs)>(t => Record(t.Item2, "pointer")));
        InputElement.KeyDownEvent.Raised.Subscribe(
            new AnonymousObserver<(object, RoutedEventArgs)>(t => Record(t.Item2, "key")));
        InputElement.TextInputEvent.Raised.Subscribe(
            new AnonymousObserver<(object, RoutedEventArgs)>(t => Record(t.Item2, "key")));
    }

    /// <summary>Ids observed so far in this process.</summary>
    public static IReadOnlyCollection<string> ObservedIds => Observed.Keys.ToList();

    private static void Record(RoutedEventArgs args, string modality)
    {
        try
        {
            if (args.Source is not Control source) return;

            var root = source.FindLogicalAncestorOfType<TopLevel>(includeSelf: true);
            if (root == null) return;
            // A bare `new Window()` is test scaffolding, not application surface;
            // counting its buttons would put rows in the gap list that no user
            // can ever reach.
            if (root.GetType() == typeof(Window)) return;
            var surface = root.GetType().Name;
            var commandNames = GuiInteractionNaming.CommandNameMap(root.DataContext);

            // ⚠️ The event source on a Button click is the inner TextBlock or
            // ContentPresenter from the control template, never the Button. Not
            // walking up here would leave the numerator at approximately zero
            // while every assertion in this file still passed.
            for (Control? node = source; node != null;
                 node = node.GetLogicalParent() as Control)
            {
                var described = GuiInteractionNaming.Describe(node, surface, commandNames);
                if (described != null)
                {
                    Note(described.Id, modality);
                    break;
                }
            }

            if (modality == "key" && args is KeyEventArgs key)
                NoteGesture(root, surface, key);
        }
        catch (Exception)
        {
            // A recorder must never be able to fail a test it is only watching.
            // A dropped observation reads as uncovered — the safe direction.
        }
    }

    /// <summary>
    /// A keyboard shortcut is declared as <c>InputGesture</c> on a menu item and
    /// dispatched by <c>MainWindow_KeyDown</c>, so it has no element of its own.
    /// Record the gesture separately when the key event matches one the surface
    /// declares — otherwise the 28 declared shortcuts could never be covered by
    /// anything.
    /// </summary>
    private static void NoteGesture(TopLevel root, string surface, KeyEventArgs key)
    {
        var gesture = new KeyGesture(key.Key, key.KeyModifiers);
        foreach (var declared in DeclaredGestures(root))
        {
            if (declared.Matches(key) || declared.Equals(gesture))
                Note($"{surface}/Gesture:{GuiInteractionNaming.Format(declared)}", "key");
        }
    }

    private static IEnumerable<KeyGesture> DeclaredGestures(ILogical root)
    {
        var stack = new Stack<ILogical>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is MenuItem { InputGesture: { } g }) yield return g;
            foreach (var child in node.LogicalChildren) stack.Push(child);
        }
    }

    private static void Note(string id, string modality) => Observed.TryAdd($"{id}\t{modality}", 0);

    private sealed class AnonymousObserver<T>(Action<T> onNext) : IObserver<T>
    {
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void OnNext(T value) => onNext(value);
    }
}
