using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.Core.Writing;

namespace Excise.App.ViewModels;

/// <summary>
/// Says how far a long file that is not a PDF is, while its later pages are still being made, and which pages could
/// not be made (<see cref="PageFileKind.Open"/>).
/// </summary>
internal sealed class PagesUnderwayNotice
{
    private const string Prefix = "Preparing pages…";
    private const int MostPagesNamed = 10;

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    private readonly OpenDocument _document;
    private readonly DocumentThumbnails _thumbnails;
    private readonly ToastService _toasts;
    private readonly Func<string> _status;
    private readonly Action<string> _setStatus;

    /// <param name="status">Reads the status bar's progress text.</param>
    /// <param name="setStatus">Sets it. Nothing else's text is replaced.</param>
    public PagesUnderwayNotice(
        OpenDocument document, DocumentThumbnails thumbnails, ToastService toasts, DocumentLifecycle lifecycle,
        Func<string> status, Action<string> setStatus)
    {
        _document = document;
        _thumbnails = thumbnails;
        _toasts = toasts;
        _status = status;
        _setStatus = setStatus;
        lifecycle.Opened += (_, _) =>
        {
            if (_document.Pdf is { Parts: { } parts } pdf)
                _ = FollowAsync(pdf, parts, Path.GetFileName(_document.FilePath));
        };
    }

    private async Task FollowAsync(object pdf, PdfFileInParts parts, string name)
    {
        while (!parts.Whole.IsCompleted)
        {
            await Task.WhenAny(parts.Whole, Task.Delay(Interval));
            if (!ReferenceEquals(pdf, _document.Pdf))
            {
                // Closed, or saved as a file of its own. Another document says its own soon enough.
                Say(string.Empty);
                return;
            }
            _thumbnails.NotifyActivity(); // Pictures of pages nobody looks at yet can wait.
            var (done, total) = parts.Progress;
            Say(parts.Whole.IsCompleted ? string.Empty : string.Create(CultureInfo.CurrentCulture, $"{Prefix} {done:N0}/{total:N0}"));
        }

        if (parts.Whole.Exception?.InnerException is { } reason)
            _toasts.ShowError($"{name} could not be prepared", reason.Message);
        else if (parts.Failures is { Count: > 0 } failures)
            Tell(failures);
    }

    private void Say(string text)
    {
        if (string.IsNullOrEmpty(_status()) || _status() == "Opening PDF…" || _status().StartsWith(Prefix, StringComparison.Ordinal))
            _setStatus(text);
    }

    private void Tell(IReadOnlyList<(int Part, Exception Reason)> failures)
    {
        if (failures.Count == 1)
        {
            _toasts.ShowWarning("A damaged page is empty here", failures[0].Reason.Message); // It names the page.
            return;
        }
        var named = string.Join(", ", failures.Take(MostPagesNamed).Select(failure => failure.Part + 1));
        _toasts.ShowWarning(
            $"{failures.Count} damaged pages are empty here",
            $"Pages {named}{(failures.Count > MostPagesNamed ? " and others" : string.Empty)}.");
    }
}
