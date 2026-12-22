using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Excise.App.Models;

namespace Excise.App.Views;

/// <summary>Help ▸ Excise Help (#2467): the <see cref="UserGuide"/>, one task at a time, with a search.</summary>
internal partial class UserGuideWindow : Window
{
    // Set, so a line with a shortcut from another font is no taller than its neighbours.
    private const double LineHeight = 20;

    public UserGuideWindow()
    {
        InitializeComponent();
        TopicList.SelectionChanged += (_, _) => ShowTopic(TopicList.SelectedItem as UserGuideTopic);
        SearchBox.TextChanged += (_, _) => Filter();
        DataContextChanged += (_, _) => Filter();
        Opened += (_, _) => SearchBox.Focus();
    }

    private void Filter()
    {
        if (DataContext is not UserGuide guide)
            return;
        var chosen = TopicList.SelectedItem as UserGuideTopic;
        var found = guide.Topics.Where(topic => topic.Matches(SearchBox.Text)).ToList();
        TopicList.ItemsSource = found;
        NothingFound.IsVisible = found.Count == 0;
        TopicList.SelectedItem = chosen != null && found.Contains(chosen) ? chosen : found.FirstOrDefault();
    }

    private void ShowTopic(UserGuideTopic? topic)
    {
        Page.Children.Clear();
        PageScroller.Offset = default;
        if (topic == null)
            return;
        Page.Children.Add(Heading(topic.Title, "dialog-title", level: 1));
        foreach (var block in topic.Blocks)
            Page.Children.Add(block.Kind switch
            {
                UserGuideBlockKind.Heading => Heading(block.Text, "settings-section", level: 2),
                UserGuideBlockKind.Bullet => Item("•", block),
                UserGuideBlockKind.Step => Item($"{block.Number}.", block),
                _ => Text(block),
            });
    }

    private static TextBlock Heading(string text, string style, int level)
    {
        var heading = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        heading.Classes.Add(style);
        AutomationProperties.SetHeadingLevel(heading, level);
        return heading;
    }

    private static Grid Item(string mark, UserGuideBlock block)
    {
        var text = Text(block);
        Grid.SetColumn(text, 1);
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("20,*"),
            Children = { new TextBlock { Text = mark, LineHeight = LineHeight }, text },
        };
    }

    private static SelectableTextBlock Text(UserGuideBlock block)
    {
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = LineHeight };
        foreach (var (part, bold) in block.Runs())
            text.Inlines!.Add(new Run(part) { FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal });
        return text;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape)
            return;
        e.Handled = true;
        if (string.IsNullOrEmpty(SearchBox.Text))
            Close();
        else
            SearchBox.Text = "";
    }
}
