using System;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Excise.App.ViewModels;

namespace Excise.App.SingleView;

/// <summary>Asks for a page, by its number or, where pages have labels such as iv, by its label (#2695).</summary>
internal partial class GoToPagePanel : UserControl
{
    private readonly PageNavigationViewModel _navigation;

    public GoToPagePanel(PageNavigationViewModel navigation, int pageCount)
    {
        _navigation = navigation;
        InitializeComponent();
        Range.Text = pageCount == 1 ? Strings.TheDocumentHas1Page : UiText.Format(Strings.Page1To, pageCount);
        AutomationProperties.SetName(Typed, Range.Text);
        Typed.Text = navigation.CurrentPageLabel;
        // Letters are needed only for labels.
        var numbered = navigation.LabelOf(1) == "1"
            && navigation.LabelOf(pageCount) == pageCount.ToString(CultureInfo.InvariantCulture);
        TextInputOptions.SetContentType(Typed, numbered ? TextInputContentType.Digits : TextInputContentType.Normal);
    }

    /// <summary>The panel is done, with the 0-based page or, when cancelled, null.</summary>
    internal event EventHandler<int?>? Finished;

    internal void FocusText()
    {
        Typed.Focus();
        Typed.SelectAll();
    }

    private void OnTextChanged(object? sender, TextChangedEventArgs e) => Problem.IsVisible = false;

    private void OnCancelClicked(object? sender, RoutedEventArgs e) => Finished?.Invoke(this, null);

    private void OnGoClicked(object? sender, RoutedEventArgs e)
    {
        if (_navigation.ResolvePageBoxText(Typed.Text) is { } page)
            Finished?.Invoke(this, page);
        else
            Problem.IsVisible = true;
    }
}
