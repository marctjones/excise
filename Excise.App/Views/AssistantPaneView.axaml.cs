using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The Assistant pane: questions about the open document.</summary>
internal partial class AssistantPaneView : UserControl
{
    public AssistantPaneView()
    {
        InitializeComponent();
        // Before the box takes Enter as a new line.
        AssistantQuestionBox.AddHandler(KeyDownEvent, OnQuestionKeyDown, RoutingStrategies.Tunnel);
        AssistantScroller.ScrollChanged += OnScrollChanged;
    }

    private void OnQuestionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || DataContext is not MainWindowViewModel { Assistant: var assistant })
            return;
        e.Handled = true;
        if (assistant.CanAsk)
            assistant.AskCommand.Execute().Subscribe();
    }

    /// <summary>Follow a growing answer, unless the reader has scrolled up.</summary>
    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentDelta.Y <= 0)
            return;
        var bottomBefore = AssistantScroller.Extent.Height - e.ExtentDelta.Y - AssistantScroller.Viewport.Height;
        if (AssistantScroller.Offset.Y - e.OffsetDelta.Y >= bottomBefore - 8)
            AssistantScroller.ScrollToEnd();
    }
}
