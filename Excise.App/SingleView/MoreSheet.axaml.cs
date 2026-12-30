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
    FormsData,
    Properties,
    Settings,
    Help,
}

/// <summary>The More panel (#2695). Made for one showing. Its switches leave it open.</summary>
internal partial class MoreSheet : UserControl
{
    private readonly MainWindowViewModel _viewModel;
    private readonly Action<MoreChoice> _choose;
    private readonly Action _switched;

    /// <param name="viewModel">The open document's.</param>
    /// <param name="choose">Is given the row that was tapped, to close the panel first.</param>
    /// <param name="switched">One of the switches was changed.</param>
    /// <param name="twoPagesFit">The screen is wide enough for two pages side by side.</param>
    public MoreSheet(MainWindowViewModel viewModel, Action<MoreChoice> choose, Action switched, bool twoPagesFit = false)
    {
        _viewModel = viewModel;
        _choose = choose;
        _switched = switched;
        DataContext = viewModel;
        InitializeComponent();
        TwoPages.IsVisible = twoPagesFit;
        BookmarkText.Text = viewModel.BookmarksPane.IsCurrentPageBookmarked ? Strings.RemoveBookmark : Strings.BookmarkThisPage;
        AutomationProperties.SetName(Bookmark, BookmarkText.Text);
        NameSwitches();
    }

    private void NameSwitches()
    {
        static string State(bool on) => on ? "on" : "off";
        AutomationProperties.SetName(CropMargins, UiText.Format(Strings.CropMargins2, State(_viewModel.Navigation.CropsMargins)));
        AutomationProperties.SetName(TwoPages, UiText.Format(Strings.TwoPages2, State(_viewModel.PageLayout.IsTwoPageView)));
        AutomationProperties.SetName(DarkPages, UiText.Format(Strings.DarkPages2, State(_viewModel.PageDisplay.IsDarkPages)));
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

    private void OnTwoPagesClicked(object? sender, RoutedEventArgs e)
    {
        _viewModel.PageLayout.ToggleTwoPageViewCommand.Execute().Subscribe();
        _viewModel.Navigation.ZoomFitWidth(); // or only a part of the two would show
        NameSwitches();
        _switched();
    }

    private void OnDarkPagesClicked(object? sender, RoutedEventArgs e)
    {
        _viewModel.PageDisplay.IsDarkPages = !_viewModel.PageDisplay.IsDarkPages;
        NameSwitches();
        _switched();
    }
}
