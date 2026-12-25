using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Excise.App.ViewModels;

namespace Excise.App.SingleView;

/// <summary>What a row of <see cref="MoreSheet"/> starts.</summary>
internal enum MoreChoice
{
    Save,
    SaveAs,
    Share,
    Print,
    GoToPage,
    RotateView,
    Bookmark,
    Properties,
    Settings,
    Help,
}

/// <summary>The More panel (#2695). Made for one showing. Its two switches leave it open.</summary>
internal partial class MoreSheet : UserControl
{
    private readonly MainWindowViewModel _viewModel;
    private readonly Action<MoreChoice> _choose;
    private readonly Action _switched;

    /// <param name="viewModel">The open document's.</param>
    /// <param name="choose">Is given the row that was tapped, to close the panel first.</param>
    /// <param name="switched">One of the switches was changed.</param>
    public MoreSheet(MainWindowViewModel viewModel, Action<MoreChoice> choose, Action switched)
    {
        _viewModel = viewModel;
        _choose = choose;
        _switched = switched;
        DataContext = viewModel;
        InitializeComponent();
        BookmarkText.Text = viewModel.BookmarksPane.IsCurrentPageBookmarked ? "Remove Bookmark" : "Bookmark This Page";
        AutomationProperties.SetName(Bookmark, BookmarkText.Text);
        NameSwitches();
    }

    private void NameSwitches()
    {
        static string State(bool on) => on ? "on" : "off";
        AutomationProperties.SetName(CropMargins, $"Crop Margins, {State(_viewModel.Navigation.CropsMargins)}");
        AutomationProperties.SetName(DarkPages, $"Dark Pages, {State(_viewModel.IsDarkPages)}");
    }

    private void OnRowClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string choice })
            _choose(Enum.Parse<MoreChoice>(choice));
    }

    private void OnCropMarginsClicked(object? sender, RoutedEventArgs e)
    {
        _viewModel.Navigation.CropsMargins = !_viewModel.Navigation.CropsMargins;
        _viewModel.Navigation.ZoomFitWidth(); // which it is about, so it shows
        NameSwitches();
        _switched();
    }

    private void OnDarkPagesClicked(object? sender, RoutedEventArgs e)
    {
        _viewModel.IsDarkPages = !_viewModel.IsDarkPages;
        NameSwitches();
        _switched();
    }
}
