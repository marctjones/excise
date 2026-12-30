using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.ViewModels;
using Excise.Core.Document;

namespace Excise.App.SingleView;

/// <summary>
/// Finds the blank margins of the pages around the one being read, for page width without them (#2695). A page
/// with something further out than the pages before it widens the view when the reader is two pages away from it.
/// </summary>
internal sealed class MarginFinder
{
    /// <summary>Pages on each side of the reader's that must fit. At page width a phone shows two or three.</summary>
    private const int Near = 2;

    /// <summary>Pages measured before they are near.</summary>
    private const int Ahead = 6;

    private readonly MainWindowViewModel _viewModel;
    private readonly Dictionary<int, PrintedColumn?> _measured = [];
    private (PdfDocument? Document, int Rotation, long RenderVersion) _of;
    private bool _running;
    private bool _stopped;

    public MarginFinder(MainWindowViewModel viewModel)
    {
        _viewModel = viewModel;
        viewModel.PropertyChanged += OnChanged;
        viewModel.Navigation.PropertyChanged += OnChanged;
        viewModel.ViewTurn.PropertyChanged += OnChanged;
        _ = FindAsync();
    }

    /// <summary>No page is being measured.</summary>
    internal bool IsDone => !_running;

    public void Stop()
    {
        _stopped = true;
        _viewModel.PropertyChanged -= OnChanged;
        _viewModel.Navigation.PropertyChanged -= OnChanged;
        _viewModel.ViewTurn.PropertyChanged -= OnChanged;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.PdfCoreDocument) or nameof(MainWindowViewModel.RenderVersion)
            or nameof(ViewRotationActions.ShownViewRotation) or nameof(PageNavigationViewModel.CurrentPageIndex)
            or nameof(PageNavigationViewModel.CropsMargins))
            _ = FindAsync();
    }

    private async Task FindAsync()
    {
        if (_running)
            return; // it looks again after each page
        _running = true;
        try
        {
            while (!_stopped && _viewModel.Navigation.CropsMargins && _viewModel.PdfCoreDocument is { } document)
            {
                var now = (document, _viewModel.ViewTurn.ShownViewRotation, _viewModel.RenderVersion);
                if (_of != now)
                {
                    _of = now;
                    _measured.Clear();
                }

                var page = _viewModel.CurrentPageIndex + 1;
                var near = Pages(document, page - Near, page + Near).ToList();
                if (near.TrueForAll(_measured.ContainsKey))
                    Include(near);
                // The page being read first, then on from it, then back.
                var next = Pages(document, page, page + Ahead).Concat(near)
                    .Where(p => !_measured.ContainsKey(p)).Select(p => (int?)p).FirstOrDefault();
                if (next is not { } number)
                    return;
                var column = await MeasureAsync(document, number, now.ShownViewRotation);
                if (_of == (_viewModel.PdfCoreDocument, _viewModel.ViewTurn.ShownViewRotation, _viewModel.RenderVersion))
                    _measured[number] = column;
            }
        }
        finally
        {
            _running = false;
        }
    }

    private void Include(List<int> pages)
    {
        PrintedColumn? all = null;
        foreach (var page in pages)
        {
            if (_measured[page] is { } column)
                all = all?.Union(column) ?? column;
        }
        if (all is { } found)
            _viewModel.Navigation.IncludePrinted(found, _of.Rotation);
    }

    private static IEnumerable<int> Pages(PdfDocument document, int first, int last)
    {
        for (var page = Math.Max(1, first); page <= Math.Min(document.PageCount, last); page++)
            yield return page;
    }

    private async Task<PrintedColumn?> MeasureAsync(PdfDocument document, int number, int rotation)
    {
        var page = document.GetPage(number).TurnedForView(rotation);
        using var work = _viewModel.DocumentWork.BeginWork(document);
        try
        {
            return await Task.Run(() => PrintedColumn.Measure(page));
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            return PrintedColumn.WholeWidth(page);
        }
    }
}
