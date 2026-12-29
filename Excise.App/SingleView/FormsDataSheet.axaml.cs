using System;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Excise.App.SingleView;

/// <summary>What a row of <see cref="FormsDataSheet"/> starts.</summary>
internal enum FormsDataChoice
{
    Import,
    ExportComments,
    ExportFormData,
}

/// <summary>Comments and form data in and out, as FDF and XFDF files (#2933). Opened from <see cref="MoreSheet"/>.</summary>
internal partial class FormsDataSheet : UserControl
{
    private readonly Action<FormsDataChoice> _choose;

    /// <param name="choose">Is given the row that was tapped, to close the panel first.</param>
    public FormsDataSheet(Action<FormsDataChoice> choose)
    {
        _choose = choose;
        InitializeComponent();
    }

    private void OnRowClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string choice })
            _choose(Enum.Parse<FormsDataChoice>(choice));
    }
}
