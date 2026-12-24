using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Excise.App.Services.Host;

namespace Excise.App.SingleView;

/// <summary>
/// Shows dialogs as panels over the page (#2678), one at a time: a panel opened from another
/// covers it until it closes. Put it last in the view, over everything else.
/// </summary>
internal sealed class PanelHost : Panel, IDialogSurface
{
    private readonly List<PanelDialog> _open = [];

    public PanelHost() => IsVisible = false;

    internal bool HasOpenPanel => _open.Count > 0;

    /// <inheritdoc />
    public IShownDialog CreateDialog(string title, Control content) =>
        new PanelDialog(this, title, content, VerticalAlignment.Center);

    /// <summary>A panel along the bottom edge, in reach of a thumb.</summary>
    internal IShownDialog CreateSheet(string title, Control content) =>
        new PanelDialog(this, title, content, VerticalAlignment.Bottom);

    /// <summary>Close the panel on top as Cancel would. False when none is open.</summary>
    internal bool CloseTop()
    {
        if (_open.Count == 0)
            return false;
        _open[^1].Close();
        return true;
    }

    /// <summary>Close every panel as Cancel would, so nothing waits for a view that has gone.</summary>
    internal void CloseAll()
    {
        foreach (var dialog in _open.AsEnumerable().Reverse().ToList())
            dialog.Close();
    }

    private void Open(PanelDialog dialog)
    {
        _open.Add(dialog);
        ShowTop();
    }

    private void Remove(PanelDialog dialog)
    {
        if (_open.Remove(dialog))
            ShowTop();
    }

    // Only the top panel is in the tree. A covered one left there would still answer Enter and
    // Escape, because a default or cancel button listens on the whole top level.
    private void ShowTop()
    {
        Children.Clear();
        if (_open.Count > 0)
            Children.Add(_open[^1].View);
        IsVisible = _open.Count > 0;
    }

    private sealed class PanelDialog : IShownDialog
    {
        // Asynchronous, so a caller's next step never runs in the middle of closing a panel.
        private readonly TaskCompletionSource<object?> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly PanelHost _host;
        private readonly Border _card;

        internal PanelDialog(PanelHost host, string title, Control content, VerticalAlignment position)
        {
            _host = host;

            var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
            heading.Classes.Add("dialog-title");
            heading.Classes.Add("panel-title");
            AutomationProperties.SetHeadingLevel(heading, 1);

            Grid.SetRow(content, 1);
            _card = new Border
            {
                MaxWidth = 440,
                VerticalAlignment = position,
                Focusable = true, // takes focus from the page when no control inside asks for it
                Child = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { heading, content } },
            };
            _card.Classes.Add("panel");
            AutomationProperties.SetName(_card, title);
            KeyboardNavigation.SetTabNavigation(_card, KeyboardNavigationMode.Cycle);

            // Fills the screen, so the page behind takes no touches while the panel is open.
            View = new Border { Child = _card };
            View.Classes.Add("panel-scrim");
        }

        internal Border View { get; }

        public double Width
        {
            get => _card.MaxWidth;
            set => _card.MaxWidth = value;
        }

        public event EventHandler? Opened;

        public void Close(object? result = null)
        {
            if (_closed.TrySetResult(result))
                _host.Remove(this);
        }

        public async Task<T> ShowAsync<T>()
        {
            View.Loaded += OnFirstLoaded;
            _host.Open(this);
            return await _closed.Task is T result ? result : default!;
        }

        private void OnFirstLoaded(object? sender, RoutedEventArgs e)
        {
            View.Loaded -= OnFirstLoaded;
            _card.Focus();
            Opened?.Invoke(this, EventArgs.Empty);
        }
    }
}
