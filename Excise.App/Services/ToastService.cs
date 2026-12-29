using System;
using System.Threading.Tasks;

namespace Excise.App.Services;

/// <summary>
/// Service for displaying toast notifications (error, info).
/// Provides a clean interface for ViewModels to request toast displays.
/// </summary>
internal class ToastService
{
    /// <summary>
    /// Event args for toast notifications.
    /// </summary>
    public class ToastEventArgs : EventArgs
    {
        public string Message { get; set; } = string.Empty;
        public string? Details { get; set; }
        public ToastSeverity Severity { get; set; }

        /// <summary>What the toast's button does; null for a toast without one.</summary>
        public ToastAction? Action { get; set; }
    }

    /// <summary>
    /// A button on a toast (#2598), such as Undo. <paramref name="RunAsync"/> reports its own failures.
    /// </summary>
    public sealed record ToastAction(string Label, Func<Task> RunAsync)
    {
        /// <summary>Open the file a command just wrote (#2603).</summary>
        public static ToastAction Open(string path, Func<string, Task> openAsync) => new(Strings.Open, () => openAsync(path));
    }

    /// <summary>
    /// Toast severity level.
    /// </summary>
    public enum ToastSeverity
    {
        Informational,
        Warning,
        Error,
        Success
    }

    /// <summary>
    /// Fired when a toast should be displayed.
    /// Subscribers typically display the toast in the UI for 5 seconds, or longer when it has a button.
    /// </summary>
    public event EventHandler<ToastEventArgs>? ToastRequested;

    /// <summary>Fired when a toast no longer holds and must go if it is still showing.</summary>
    public event EventHandler<ToastEventArgs>? ToastDismissed;

    /// <summary>
    /// Show an error toast notification.
    /// </summary>
    public void ShowError(string message, string? details = null)
    {
        Show(message, details, ToastSeverity.Error);
    }

    /// <summary>
    /// Show an informational toast notification.
    /// </summary>
    public void ShowInfo(string message, string? details = null)
    {
        Show(message, details, ToastSeverity.Informational);
    }

    /// <summary>
    /// Show a warning toast notification.
    /// </summary>
    public void ShowWarning(string message, string? details = null)
    {
        Show(message, details, ToastSeverity.Warning);
    }

    /// <summary>
    /// Show a success toast notification.
    /// </summary>
    /// <returns>The toast, for <see cref="Dismiss"/>.</returns>
    public ToastEventArgs ShowSuccess(string message, string? details = null, ToastAction? action = null) =>
        Show(message, details, ToastSeverity.Success, action);

    /// <summary>Take the toast down if it is still showing, because what it says or offers is out of date.</summary>
    public void Dismiss(ToastEventArgs toast) => ToastDismissed?.Invoke(this, toast);

    /// <summary>
    /// Internal method to show a toast with specified severity.
    /// </summary>
    private ToastEventArgs Show(string message, string? details, ToastSeverity severity, ToastAction? action = null)
    {
        var toast = new ToastEventArgs
        {
            Message = message,
            Details = details,
            Severity = severity,
            Action = action
        };
        ToastRequested?.Invoke(this, toast);
        return toast;
    }
}
