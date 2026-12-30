using Excise.App.Services;
using Excise.Avalonia.Controls;
using ReactiveUI;
using System;
using System.Reactive;
using System.Threading.Tasks;
using Excise.Objects.Primitives;

namespace Excise.App.ViewModels;

/// <summary>The two tools that take a box dragged on the page: Crop (#2375) and Copy Area as Image (#2327).</summary>
internal sealed class AreaToolActions
{
    private readonly OpenDocument _document;
    private readonly PageTool _tool;
    private readonly PageImageCopyActions _imageCopy;
    private readonly PageCropActions _crop;

    internal AreaToolActions(OpenDocument document, PageTool tool, PageImageCopyActions imageCopy, PageCropActions crop, ToastService toastService)
    {
        _document = document;
        _tool = tool;
        _imageCopy = imageCopy;
        _crop = crop;
        ToggleCropModeCommand = ReactiveCommand.Create(ToggleCropMode);
        ToggleCopyAreaModeCommand = ReactiveCommand.Create(ToggleCopyAreaMode);
        CropRectDrawnCommand = ViewerEventCommand.CreateFromTask<CropRectDrawnEventArgs>(
            toastService, Strings.Cropping, e => OnCropRectDrawnAsync(e.Rect, e.PageNumber));
    }

    public ReactiveCommand<CropRectDrawnEventArgs, Unit> CropRectDrawnCommand { get; }

    /// <summary>Document > Crop Pages (#2375): arm or put down the Crop tool.</summary>
    public ReactiveCommand<Unit, Unit> ToggleCropModeCommand { get; }

    /// <summary>Edit > Copy Area as Image (#2327): the next drag on the page copies what is inside it.</summary>
    public ReactiveCommand<Unit, Unit> ToggleCopyAreaModeCommand { get; }

    internal void ToggleCopyAreaMode()
    {
        if (_tool.Is(ActiveTool.CopyArea))
            _tool.Set(ActiveTool.CopyArea, on: false);
        else if (_document.IsLoaded && _imageCopy.EnsureAllowed())
            _tool.Activate(ActiveTool.CopyArea);
    }

    internal void ToggleCropMode()
    {
        if (_tool.Is(ActiveTool.Crop))
            _tool.Set(ActiveTool.Crop, on: false);
        else if (_document.IsLoaded && _crop.EnsureAllowed())
            _tool.Activate(ActiveTool.Crop);
    }

    /// <summary>The Crop tool is put down once pages are cropped, and stays for another try after Cancel.</summary>
    internal async Task OnCropRectDrawnAsync(PdfRectangle keep, int pageNumber)
    {
        if (_tool.Is(ActiveTool.CopyArea))
        {
            _tool.Set(ActiveTool.CopyArea, on: false);
            await _imageCopy.CopyAreaAsync(keep, pageNumber);
            return;
        }
        if (await _crop.CropAsync(keep, pageNumber))
            _tool.Set(ActiveTool.Crop, on: false);
    }
}
