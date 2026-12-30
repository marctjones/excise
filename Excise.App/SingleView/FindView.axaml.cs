using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.App.Models;
using Excise.App.ViewModels;

namespace Excise.App.SingleView;

/// <summary>Find on the phone (#2692): the field, and the list of matches, which a finger drags lower to see more of the page.</summary>
internal partial class FindView : UserControl
{
    // The handle and the line under it stay on screen, and so does some of the page.
    private const double LeastList = 72, LeastPage = 96;

    private double _share = 0.4;
    private double? _heightBeforeDrag;
    private double? _widthBeside;

    public FindView()
    {
        InitializeComponent();
        Handle.Dragged += (_, distance) =>
        {
            _heightBeforeDrag ??= List.Bounds.Height;
            SetListHeight(_heightBeforeDrag.Value - distance);
        };
        Handle.Dropped += (_, _) =>
        {
            if (_heightBeforeDrag == null || Bounds.Height <= 0)
                return;
            _heightBeforeDrag = null;
            _share = List.Height / Bounds.Height;
            CoverageChanged?.Invoke(this, EventArgs.Empty);
        };
        SizeChanged += (_, _) => SetListHeight(_share * Bounds.Height);
        List.SizeChanged += (_, _) =>
        {
            // Not at each step of a drag: the page would be laid out again under the finger.
            if (_heightBeforeDrag == null)
                CoverageChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    /// <summary>The field or the list covers more or less of the page.</summary>
    public event EventHandler? CoverageChanged;

    /// <summary>The way the text is matched is to be chosen.</summary>
    public event EventHandler? OptionsRequested;

    /// <summary>The reader is done typing.</summary>
    public event EventHandler? TypingFinished;

    /// <summary>The width this takes at the left of the page, or null for the top and bottom of the screen.</summary>
    internal double? WidthBeside
    {
        get => _widthBeside;
        set
        {
            if (_widthBeside == value)
                return;
            _widthBeside = value;
            var beside = value != null;
            Width = value ?? double.NaN;
            HorizontalAlignment = beside ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            Edge.BorderThickness = new Thickness(0, 0, beside ? 1 : 0, 0);
            Parts.RowDefinitions = new RowDefinitions(beside ? "Auto,0,*" : "Auto,*,Auto");
            Handle.IsVisible = !beside;
            List.Classes.Set("sheet", !beside);
            List.Classes.Set("beside", beside);
            SetListHeight(_share * Bounds.Height);
            CoverageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>What this covers of the page: its left side, or its top and bottom.</summary>
    internal Thickness Covered => _widthBeside is { } width ? new(width, 0, 0, 0) : new(0, Bar.Bounds.Height, 0, List.Bounds.Height);

    /// <summary>Puts the caret in the field with its text selected, so typing starts a new search.</summary>
    internal void FocusField() => Dispatcher.UIThread.Post(() =>
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    });

    private void SetListHeight(double height) =>
        List.Height = _widthBeside != null ? double.NaN : Math.Clamp(height, LeastList, Math.Max(LeastList, Bounds.Height - Bar.Bounds.Height - LeastPage));

    private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not MainWindowViewModel viewModel)
            return;
        e.Handled = true;
        viewModel.Search.FindFromSearchBox(backwards: false);
        TypingFinished?.Invoke(this, EventArgs.Empty);
    }

    private void OnOptionsClicked(object? sender, RoutedEventArgs e) => OptionsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>A tap on the current match goes back to it: the selection does not change, so the binding says nothing.</summary>
    private void OnMatchTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel
            && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is SearchMatch match)
            viewModel.Search.JumpToSearchMatch(match);
    }
}
