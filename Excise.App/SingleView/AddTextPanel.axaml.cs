using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Excise.Core.Graphics;

namespace Excise.App.SingleView;

/// <summary>Asks for the text to put on the page (#2693).</summary>
internal partial class AddTextPanel : UserControl
{
    public AddTextPanel() => InitializeComponent();

    /// <summary>The panel is done, with the text or, when cancelled, null.</summary>
    internal event EventHandler<string?>? Finished;

    internal void FocusText() => Typed.Focus();

    private void OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        var text = Typed.Text ?? string.Empty;
        var missing = PdfFont.Helvetica(12).FindUnencodableCharacters(text);
        Problem.IsVisible = missing.Count > 0;
        Problem.Text = UiText.Format(Strings.TheFontForThisTextHas, string.Join(" ", missing.Take(8)));
        PlaceButton.IsEnabled = missing.Count == 0 && !string.IsNullOrWhiteSpace(text);
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e) => Finished?.Invoke(this, null);

    private void OnPlaceClicked(object? sender, RoutedEventArgs e) => Finished?.Invoke(this, Typed.Text);
}
