using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using AwesomeAssertions;
using Excise.Avalonia.Controls;

namespace Excise.Avalonia.Tests;

/// <summary>
/// #2431: every viewer event a host can bind as a command runs that command with
/// the event's arguments, and only when the command can execute.
/// </summary>
public class ViewerEventCommandTests
{
    private static Task<T> OnUiThread<T>(Func<T> body) =>
        HeadlessSessionGuard.Session().Dispatch(body, CancellationToken.None);

    private static IEnumerable<(EventInfo Event, PropertyInfo Command)> CommandedEvents() =>
        typeof(PdfViewerControl).GetEvents(BindingFlags.Public | BindingFlags.Instance)
            .Select(e => (Event: e, Command: typeof(PdfViewerControl).GetProperty(e.Name + "Command")))
            .Where(p => p.Command != null)
            .Select(p => (p.Event, p.Command!));

    [Fact]
    public async Task EachEvent_RunsItsBoundCommand_WithTheEventArguments()
    {
        var pairs = CommandedEvents().ToList();
        pairs.Should().HaveCount(19, "one command per viewer event except PageChanged (bind CurrentPage)");

        await OnUiThread(() =>
        {
            var viewer = new PdfViewerControl();
            foreach (var (evt, commandProperty) in pairs)
            {
                var command = new RecordingCommand(canExecute: true);
                commandProperty.SetValue(viewer, command);
                var args = Raise(viewer, evt);
                command.Executed.Should().ContainSingle($"{evt.Name} runs {commandProperty.Name}")
                    .Which.Should().BeSameAs(args);
            }
            return true;
        });
    }

    [Fact]
    public async Task AnEvent_DoesNotRunACommandThatCannotExecute()
    {
        await OnUiThread(() =>
        {
            var viewer = new PdfViewerControl();
            var command = new RecordingCommand(canExecute: false);
            viewer.FormFieldEditRejectedCommand = command;
            Raise(viewer, typeof(PdfViewerControl).GetEvent(nameof(PdfViewerControl.FormFieldEditRejected))!);
            command.Executed.Should().BeEmpty();
            return true;
        });
    }

    // Raises the event the way the control does, through its backing delegate.
    private static object Raise(PdfViewerControl viewer, EventInfo evt)
    {
        var field = typeof(PdfViewerControl).GetField(evt.Name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        var handler = (Delegate)field.GetValue(viewer)!;
        var argsType = evt.EventHandlerType!.GetGenericArguments()[0];
        var args = RuntimeHelpers.GetUninitializedObject(argsType);
        handler.DynamicInvoke(viewer, args);
        return args;
    }

    private sealed class RecordingCommand(bool canExecute) : ICommand
    {
        public List<object?> Executed { get; } = new();
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => canExecute;
        public void Execute(object? parameter) => Executed.Add(parameter);
    }
}
