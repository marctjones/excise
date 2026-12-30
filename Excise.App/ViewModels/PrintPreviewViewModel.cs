using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Excise.App.Services.Host;
using Excise.App.Services.Printing;
using Excise.Core.Document;
using ReactiveUI;
using SkiaSharp;

namespace Excise.App.ViewModels;

/// <summary>
/// The sheets of paper as they will print, one at a time (#2374), drawn by Excise's renderer. It reads
/// the document it is given until <see cref="DisposeAsync"/> completes.
/// </summary>
internal sealed class PrintPreviewViewModel : ReactiveObject, IAsyncDisposable
{
    /// <summary>The longer edge of a sheet's picture: enough for the window on a high-resolution screen.</summary>
    private const double LongEdgePixels = 960;

    private readonly PdfDocument _document;
    private readonly IThumbnailImageFactory _images;
    private IReadOnlyList<int> _pages;
    private PrintPaper _paper;
    private PrintScalingMode _scaling;
    private int _index;
    private IImage? _image;
    private string? _problem;
    private CancellationTokenSource? _drawing;

    internal PrintPreviewViewModel(
        PdfDocument document, PrintPaper paper, PrintScalingMode scaling, IThumbnailImageFactory? images = null)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _paper = paper ?? throw new ArgumentNullException(nameof(paper));
        _scaling = scaling;
        _images = images ?? AvaloniaThumbnailImageFactory.Instance;
        _pages = Enumerable.Range(0, document.PageCount).ToArray();
        PreviousCommand = ReactiveCommand.Create(() => Show(_index - 1), WhenPositionChanges(() => _index > 0));
        NextCommand = ReactiveCommand.Create(() => Show(_index + 1), WhenPositionChanges(() => _index < _pages.Count - 1));
        Redraw();
    }

    public ReactiveCommand<Unit, Unit> PreviousCommand { get; }

    public ReactiveCommand<Unit, Unit> NextCommand { get; }

    /// <summary>The sheet in view, or null until it is drawn.</summary>
    public IImage? Image
    {
        get => _image;
        private set => this.RaiseAndSetIfChanged(ref _image, value);
    }

    /// <summary>Why the sheet in view could not be drawn.</summary>
    public string? Problem
    {
        get => _problem;
        private set => this.RaiseAndSetIfChanged(ref _problem, value);
    }

    public string Position => UiText.Format(Strings.SheetOf, _index + 1, _pages.Count);

    /// <summary>Completes when the sheet in view is drawn.</summary>
    internal Task Drawn { get; private set; } = Task.CompletedTask;

    internal void SetPaper(PrintPaper paper)
    {
        if (paper == _paper)
            return;
        _paper = paper;
        Redraw();
    }

    internal void SetScaling(PrintScalingMode scaling)
    {
        if (scaling == _scaling)
            return;
        _scaling = scaling;
        Redraw();
    }

    /// <summary>Which pages print, from 0. An empty list changes nothing.</summary>
    internal void SetPages(IReadOnlyList<int> pages)
    {
        if (pages.Count == 0 || pages.SequenceEqual(_pages))
            return;
        _pages = pages;
        Show(0);
    }

    public async ValueTask DisposeAsync()
    {
        _drawing?.Cancel();
        await Drawn;
        _drawing?.Dispose();
        ShowImage(null);
    }

    private void Show(int index)
    {
        _index = Math.Clamp(index, 0, _pages.Count - 1);
        this.RaisePropertyChanged(nameof(Position));
        Redraw();
    }

    private void Redraw()
    {
        _drawing?.Cancel();
        _drawing = new CancellationTokenSource();
        Drawn = DrawAsync(Drawn, _pages[_index], _drawing.Token);
    }

    /// <summary>One drawing at a time, because they share the document; a newer one cancels those before it.</summary>
    private async Task DrawAsync(Task before, int page, CancellationToken cancellationToken)
    {
        await before;
        var (paper, scaling) = (_paper, _scaling);
        try
        {
            using var picture = await Task.Run(
                () =>
                {
                    var shape = _document.GetPage(page + 1);
                    return PrintSheetPicture.Draw(
                        _document, page, paper.Area.For(shape.VisualWidth, shape.VisualHeight), scaling,
                        LongEdgePixels / Math.Max(paper.Width, paper.Height), cancellationToken);
                },
                cancellationToken);
            if (cancellationToken.IsCancellationRequested)
                return;
            ShowImage(_images.Create(picture));
            Problem = null;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            ShowImage(null);
            Problem = UiText.Format(Strings.ThisSheetCannotBeShown, ex.Message);
        }
    }

    private void ShowImage(IImage? image)
    {
        var old = Image;
        Image = image;
        if (old != null)
            _images.Release(old);
    }

    private IObservable<bool> WhenPositionChanges(Func<bool> enabled) =>
        Changed.Where(change => change.PropertyName == nameof(Position))
            .Select(_ => enabled())
            .StartWith(enabled());
}
