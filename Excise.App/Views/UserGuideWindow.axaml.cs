using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Excise.App.Controls;
using Excise.App.Models;

namespace Excise.App.Views;

/// <summary>Help ▸ Excise Help (#2467): the <see cref="UserGuide"/>, one task at a time, with a search.</summary>
internal partial class UserGuideWindow : Window
{
    public UserGuideWindow()
    {
        InitializeComponent();
        GuideLanguage.IsVisible = InterfaceLanguages.IsTranslated;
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
        Page.Children.Add(UserGuidePage.Heading(topic.Title, "dialog-title", level: 1));
        Page.Children.AddRange(UserGuidePage.Build(topic));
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
