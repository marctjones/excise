using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Excise.App.ViewModels;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using ReactiveUI;
using System.Linq;

namespace Excise.App.Views;

/// <summary>
/// A click on a form's empty signature box (#2587) offers the two ways to sign it. With a tool on,
/// the click is the tool's.
/// </summary>
internal sealed class MainWindowSignatureField
{
    private readonly MainWindow _window;

    internal MainWindowSignatureField(MainWindow window) => _window = window;

    private (Point At, int PageNumber, PdfField Field)? _pressedSignatureField;

    internal void NoteSignatureFieldPress(MainWindowViewModel viewModel, PointerPressedEventArgs e)
    {
        _pressedSignatureField = null;
        if (_window.Viewer is not { InteractionMode: InteractionMode.None or InteractionMode.TextSelection } viewer
            || !e.GetCurrentPoint(viewer).Properties.IsLeftButtonPressed
            || e.Source is not Visual source || !source.GetSelfAndVisualAncestors().Contains(viewer))
            return;
        var at = e.GetPosition(viewer);
        if (viewer.TryGetPagePoint(at, out var page, out var x, out var y)
            && viewModel.Signatures.UnsignedSignatureFieldAt(page, x, y) is { } field)
            _pressedSignatureField = (at, page, field);
    }

    internal void OnSignatureFieldReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressedSignatureField is not { } pressed)
            return;
        _pressedSignatureField = null;
        // A drag scrolls the page or selects text.
        if (_window.Viewer is not { } viewer || _window.DataContext is not MainWindowViewModel viewModel
            || Point.Distance(e.GetPosition(viewer), pressed.At) > 4)
            return;
        SignatureFieldMenu(viewModel, pressed.PageNumber, pressed.Field).ShowAt(viewer, showAtPointer: true);
    }

    internal static MenuFlyout SignatureFieldMenu(MainWindowViewModel viewModel, int pageNumber, PdfField field) => new()
    {
        Items =
        {
            new MenuItem
            {
                Header = Strings.PlaceMySignature3_Menu,
                IsEnabled = viewModel.Permissions.CanAnnotateContent,
                Command = ReactiveCommand.CreateFromTask(() => viewModel.Signatures.PlaceSignatureInFieldAsync(pageNumber, field)),
            },
            new MenuItem
            {
                Header = Strings.SignWithCertificate_Menu,
                Command = ReactiveCommand.CreateFromTask(() => viewModel.CertificateSigning.SignAsync(field.FullName)),
            },
        },
    };
}
