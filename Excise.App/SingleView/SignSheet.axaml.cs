using System;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Excise.App.ViewModels;

namespace Excise.App.SingleView;

/// <summary>The Sign panel (#2693). Made for one showing.</summary>
internal partial class SignSheet : UserControl
{
    private readonly MainWindowViewModel _viewModel;
    private readonly Action<Func<Task>> _choose;
    private readonly Func<Task> _addText;
    private readonly Func<Task> _edit;

    /// <param name="viewModel">The open document's.</param>
    /// <param name="choose">Is given what was chosen, to close the panel first.</param>
    /// <param name="addText">Asks for the text and then places it.</param>
    /// <param name="edit">Shows the list of saved signatures.</param>
    public SignSheet(MainWindowViewModel viewModel, Action<Func<Task>> choose, Func<Task> addText, Func<Task> edit)
    {
        _viewModel = viewModel;
        _choose = choose;
        _addText = addText;
        _edit = edit;
        InitializeComponent();
        Fill(MySignature, viewModel.Signatures.UsualPicture(initials: false), Strings.MySignature, Strings.AddSignature2);
        Fill(MyInitials, viewModel.Signatures.UsualPicture(initials: true), Strings.MyInitials, Strings.AddInitials2);
    }

    private static void Fill(Button button, IImage? picture, string name, string nameWhenNone)
    {
        var label = picture == null ? nameWhenNone : name;
        AutomationProperties.SetName(button, label);
        var text = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        if (picture == null)
        {
            button.Content = text;
            return;
        }
        // The ink is for paper, so it has paper behind it in the dark theme too.
        var paper = new Border
        {
            Background = Brushes.White,
            Padding = new global::Avalonia.Thickness(8),
            Height = 72,
            Child = new Image { Source = picture, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly },
        };
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Content = new StackPanel { Spacing = 8, Children = { paper, text } };
    }

    private void OnSignatureClicked(object? sender, RoutedEventArgs e) =>
        _choose(() => _viewModel.Signatures.PlaceAsync(initials: false));

    private void OnInitialsClicked(object? sender, RoutedEventArgs e) =>
        _choose(() => _viewModel.Signatures.PlaceAsync(initials: true));

    private void OnEditClicked(object? sender, RoutedEventArgs e) => _choose(_edit);

    private void OnTextClicked(object? sender, RoutedEventArgs e) => _choose(_addText);

    private void OnMarkClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string mark })
            _choose(() => _viewModel.QuickMarks.PlaceAsync(Enum.Parse<Excise.Core.Document.PdfQuickMark>(mark)));
    }
}
