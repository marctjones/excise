using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.App.ViewModels;
using Excise.Core.Document;

namespace Excise.App.SingleView;

/// <summary>Filling in a form on the one-screen view: the bar over the focused field.</summary>
internal sealed class SingleMainViewFormFill
{
    private const double FillInZoom = 1.0;

    private readonly SingleMainView _view;
    private PdfField? _fieldBeingFilledIn;
    private bool _backToPageWidth;
    private double? _heldZoom;
    private bool _formBarUpdatePosted;

    internal SingleMainViewFormFill(SingleMainView view) => _view = view;

    internal static Control? FieldOf(object? source)
    {
        for (var current = source as StyledElement; current != null; current = current.Parent)
        {
            if (current is Control { Tag: PdfField } input)
                return input;
        }
        return null;
    }

    internal void UpdateFormBarSoon()
    {
        if (_formBarUpdatePosted)
            return;
        _formBarUpdatePosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _formBarUpdatePosted = false;
            UpdateFormBar();
        }, DispatcherPriority.Background);
    }

    internal void UpdateFormBar()
    {
        var focused = TopLevel.GetTopLevel(_view)?.FocusManager?.GetFocusedElement();
        if (_view.Connected is not { } viewModel || FieldOf(focused) is not { Tag: PdfField field } input
            || (!_view.FormBar.IsVisible && focused is not TextBox))
        {
            _view.FormBar.IsVisible = false;
            _view.Arrange();
            if (_view.FocusHolder.IsFocused)
                _view.Viewer.Focus();
            if (_heldZoom != null && _view.Connected?.ZoomLevel == _heldZoom)
                _view.Connected.Navigation.ZoomFitWidth();
            _heldZoom = null;
            _fieldBeingFilledIn = null;
            return;
        }

        if (!_view.FormBar.IsVisible)
        {
            if (_view.Find.IsVisible)
            {
                viewModel.Search.CloseSearchCommand?.Execute().Subscribe();
                input.Focus();
            }
            _backToPageWidth = viewModel.Navigation.FitMode == ZoomFitMode.FitWidth;
            _heldZoom = _view.OpensBeside && _backToPageWidth ? viewModel.ZoomLevel : null;
            if (_heldZoom is { } pageWidth)
                viewModel.Navigation.SetManualZoom(pageWidth);
            _view.Bars.IsVisible = true;
            _view.FormBar.IsVisible = true;
            _view.UpdateLayout();
            _view.Arrange();
            _view.UpdateLayout();
        }
        _view.FormFieldName.Text = AutomationProperties.GetName(input);
        if (field.FullName == _fieldBeingFilledIn?.FullName)
            return;
        _fieldBeingFilledIn = field;
        var held = _heldZoom == viewModel.ZoomLevel;
        _view.Viewer.ShowFocusedFormField(focused is TextBox ? FillInZoom : 0);
        if (held)
            _heldZoom = viewModel.ZoomLevel;
    }

    internal void OnPreviousFieldClicked(object? sender, RoutedEventArgs e) => _view.Viewer.MoveToFormField(backward: true);

    internal void OnNextFieldClicked(object? sender, RoutedEventArgs e) => _view.Viewer.MoveToFormField(backward: false);

    internal void OnDoneFillingClicked(object? sender, RoutedEventArgs e) => FinishFillingIn();

    internal void OnViewerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !_view.FormBar.IsVisible || e.Source is not TextBox { AcceptsReturn: false })
            return;
        e.Handled = true;
        if (!_view.Viewer.MoveToFormField(backward: false))
            FinishFillingIn();
    }

    internal void FinishFillingIn()
    {
        _view.Viewer.CommitFormFieldTyping();
        _view.Viewer.Focus();
        if (_backToPageWidth)
            _view.Connected?.Navigation.ZoomFitWidth();
    }
}
