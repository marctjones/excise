using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Excise.App.Models;
using Excise.App.ViewModels;

namespace Excise.App.SingleView;

/// <summary>An open document in the list. <paramref name="Page"/> is null for one that is not loaded.</summary>
internal sealed record OpenDocumentRow(SingleDocument Document, string Name, string Place, bool HasUnsavedChanges, PageThumbnail? Page)
{
    public string AccessibleName =>
        string.Join(", ", new[] { Name, Place, HasUnsavedChanges ? Strings.NotSaved : "" }.Where(part => part.Length > 0));

    public string CloseName => UiText.Format(Strings.Close2, Name);
}

/// <summary>The list of open documents (#2694): a tap goes to one, a cross closes it. Made for one showing.</summary>
internal partial class OpenDocumentsSheet : UserControl
{
    private readonly SingleViewSession _session;
    private readonly Action<Func<Task>> _leave;
    private IReadOnlyList<OpenDocumentRow> _rows = [];

    /// <param name="session">The open documents.</param>
    /// <param name="leave">Is given what to do next, to close the list first.</param>
    public OpenDocumentsSheet(SingleViewSession session, Action<Func<Task>> leave)
    {
        _session = session;
        _leave = leave;
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShowDocuments();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        LetPicturesGo();
    }

    private void ShowDocuments()
    {
        LetPicturesGo();
        _rows = _session.Documents.Where(document => document.Path != null).Select(RowOf).ToList();
        foreach (var row in _rows)
        {
            if (row is not { Page: { } page, Document.ViewModel: { } viewModel })
                continue;
            viewModel.ThumbnailSession.NotifyViewport(page.PageIndex, isVisible: true);
            _ = viewModel.ThumbnailSession.EnsureLoadedAsync(page.PageIndex);
        }
        Documents.ItemsSource = _rows;
    }

    private void LetPicturesGo()
    {
        foreach (var row in _rows)
        {
            if (row.Page is { } page)
                row.Document.ViewModel?.ThumbnailSession.NotifyViewport(page.PageIndex, isVisible: false);
        }
        _rows = [];
    }

    private OpenDocumentRow RowOf(SingleDocument document)
    {
        var name = Path.GetFileName(document.Path!);
        if (!document.IsLoaded)
        {
            var place = _session.RememberedPage(document) is { } remembered ? UiText.Format(Strings.Page2, remembered) : "";
            return new OpenDocumentRow(document, name, place, document.HasUnsavedChanges, Page: null);
        }
        var viewModel = document.ViewModel!;
        return new OpenDocumentRow(
            document, name, UiText.Format(Strings.PageOf, viewModel.DisplayPageNumber, viewModel.TotalPages), document.HasUnsavedChanges,
            viewModel.PageThumbnails.ElementAtOrDefault(viewModel.CurrentPageIndex));
    }

    private void OnDocumentClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: OpenDocumentRow row })
            _leave(() => _session.BringForwardAsync(row.Document));
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: OpenDocumentRow { Document: var document } })
            return;
        if (!_session.ClosesUnseen(document))
        {
            _leave(() => _session.CloseAsync(document));
            return;
        }
        _ = _session.CloseAsync(document); // at once, because nothing is asked
        ShowDocuments();
    }

    private void OnOpenFileClicked(object? sender, RoutedEventArgs e) =>
        _leave(() => _session.ViewModel.OpenFileCommand.Execute().ToTask());
}
