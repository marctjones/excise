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
    private double? _sheetsUnder;

    public PanelHost() => IsVisible = false;

    /// <inheritdoc />
    public IShownDialog CreateDialog(string title, Control content) =>
        new PanelDialog(this, title, content, isSheet: false);

    /// <summary>
    /// A panel along the bottom edge, in reach of a thumb. Dragging it down or a tap above it closes
    /// it. <paramref name="name"/> is for a screen reader. <paramref name="tall"/> gives it most of the
    /// screen whatever it holds, so it keeps its size while what it shows changes.
    /// </summary>
    internal IShownDialog CreateSheet(string name, Control content, bool tall = false) =>
        new PanelDialog(this, name, content, isSheet: true, tall);

    /// <summary>
    /// The height of a tablet's bar, for a sheet to drop down from it at the right, where its button is.
    /// Null for a sheet along the bottom edge.
    /// </summary>
    internal double? SheetsUnder
    {
        get => _sheetsUnder;
        set
        {
            if (_sheetsUnder == value)
                return;
            _sheetsUnder = value;
            foreach (var dialog in _open)
                dialog.Place();
        }
    }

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
        private readonly Control _top;
        private readonly bool _isSheet, _tall;

        /// <summary>
        /// How much of the screen's height a sheet can take, so the page still shows above it. On a wide screen
        /// it takes all of it, for the page shows beside it.
        /// </summary>
        private const double SheetShare = 0.82;

        /// <summary>
        /// Below this a dialog leaves out its heading and most of its spacing: over the keyboard of a phone held
        /// sideways there are some 160.
        /// </summary>
        private const double Low = 240;

        internal PanelDialog(PanelHost host, string title, Control content, bool isSheet, bool tall = false)
        {
            _host = host;
            _isSheet = isSheet;
            _tall = tall;

            _top = isSheet ? Handle() : Heading(title);
            Grid.SetRow(content, 1);
            _card = new Border
            {
                MaxWidth = 440,
                VerticalAlignment = isSheet ? VerticalAlignment.Bottom : VerticalAlignment.Center,
                Focusable = true, // takes focus from the page when no control inside asks for it
                Child = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { _top, content } },
            };
            _card.Classes.Add("panel");
            AutomationProperties.SetName(_card, title);
            KeyboardNavigation.SetTabNavigation(_card, KeyboardNavigationMode.Cycle);

            // Fills the screen, so the page behind takes no touches while the panel is open.
            View = new Border { Child = _card };
            View.Classes.Add("panel-scrim");
            if (!isSheet)
            {
                View.SizeChanged += (_, e) => View.Classes.Set("low", e.NewSize.Height < Low);
                return;
            }

            _card.Classes.Add("sheet");
            View.Classes.Add("sheet");
            View.SizeChanged += (_, _) => Place();
            Place();
            View.Tapped += (_, e) =>
            {
                if (ReferenceEquals(e.Source, View))
                    Close();
            };
        }

        /// <summary>Puts a sheet where it goes on this screen; a dialog stays in the middle.</summary>
        internal void Place()
        {
            if (!_isSheet)
                return;
            const double gap = 8, width = 400;
            var under = _host.SheetsUnder;
            _top.IsVisible = under == null; // nothing to drag it down from
            _card.Classes.Set("sheet", under == null);
            _card.VerticalAlignment = under == null ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            _card.HorizontalAlignment = under == null ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
            _card.Width = under == null ? double.NaN : width;
            _card.Padding = new Thickness(0, under == null ? 0 : 12, 0, 0); // in place of the handle; a sheet has none
            _card.Margin = under is { } bar ? new Thickness(gap, bar + gap, gap, gap) : default;
            var size = View.Bounds.Size;
            if (size.Height <= 0)
                return;
            _card.MaxHeight = under is { } top ? Math.Max(0, size.Height - top - (2 * gap))
                : size.Height * (size.Width > size.Height ? 1 : SheetShare);
            _card.Height = _tall ? _card.MaxHeight : double.NaN;
        }

        private static TextBlock Heading(string title)
        {
            var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
            heading.Classes.Add("dialog-title");
            heading.Classes.Add("panel-title");
            AutomationProperties.SetHeadingLevel(heading, 1);
            return heading;
        }

        private SheetHandle Handle()
        {
            const double farEnoughToClose = 80;
            var handle = new SheetHandle();
            handle.Dragged += (_, distance) => _card.RenderTransform = new TranslateTransform(0, Math.Max(0, distance));
            handle.Dropped += (_, distance) =>
            {
                _card.RenderTransform = null;
                if (distance > farEnoughToClose)
                    Close();
            };
            return handle;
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
