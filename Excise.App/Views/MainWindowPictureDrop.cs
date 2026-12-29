using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Excise.App.Services;
using Excise.App.ViewModels;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Formats.Pictures;

namespace Excise.App.Views;

/// <summary>A picture dropped on a page asks what to do with it (#2462).</summary>
internal sealed class MainWindowPictureDrop
{
    private readonly MainWindow _window;

    internal MainWindowPictureDrop(MainWindow window) => _window = window;

    /// <summary>The open menu, or null.</summary>
    internal ContextMenu? PictureDropMenu { get; private set; }

    /// <summary>
    /// Show the menu when one picture was dropped on a page. False for anything else, which opens as
    /// it always has: a PDF, several files, or a drop beside the page.
    /// </summary>
    internal bool OfferPictureChoices(MainWindowViewModel viewModel, IReadOnlyList<IStorageItem> files, DragEventArgs e)
    {
        if (files.Count != 1 || _window.Viewer is not { IsEffectivelyVisible: true } viewer
            || DroppedPdfResolver.ResolvePageFiles(files) is not [var path] || !ImagePages.IsImage(path))
            return false;
        var at = e.GetPosition(viewer);
        if (!new Rect(viewer.Bounds.Size).Contains(at)
            || !viewer.TryGetPagePoint(at, out var page, out var x, out var y)
            || !viewModel.PictureDrop.IsOnPage(page, x, y))
            return false;

        var actions = viewModel.PictureDrop;
        var menu = new ContextMenu
        {
            Placement = PlacementMode.AnchorAndGravity,
            PlacementAnchor = PopupAnchor.TopLeft,
            PlacementGravity = PopupGravity.BottomRight,
            PlacementRect = new Rect(at, new Size(1, 1)),
            ItemsSource = new object[]
            {
                Item(Strings.AddPictureHere_Menu, () => actions.AddHereAsync(path, page, x, y)),
                Item(Strings.PlaceAsSignature_Menu, () => actions.PlaceAsSignatureAsync(path, page, x, y)),
                Item(Strings.AddAsWatermark_Menu, () => actions.AddWatermarkAsync(path, page)),
                new Separator(),
                Item(Strings.OpenAsNewDocument_Menu, () => MainWindowDropSurface.AcceptDroppedFilesAsync(viewModel, files, insertAt: null)),
            },
        };
        menu.Closed += (_, _) => PictureDropMenu = null;
        PictureDropMenu = menu;
        // The program the picture came from is still in front, and a menu there would not get the keyboard.
        _window.Activate();
        menu.Open(viewer);
        return true;

        static MenuItem Item(string header, Func<Task> run)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => _ = run();
            return item;
        }
    }
}
