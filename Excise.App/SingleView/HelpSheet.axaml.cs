using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Excise.App.Controls;
using Excise.App.Models;
using Excise.App.ViewModels;

namespace Excise.App.SingleView;

/// <summary>Help on a phone (#2695): its own short guide, and what About shows on the desktop.</summary>
internal partial class HelpSheet : UserControl
{
    internal const string GuideResource = "help/phone.md";

    /// <param name="open">Shows a page over this one. A screen reader calls it by the title.</param>
    public HelpSheet(Action<string, Control> open)
    {
        InitializeComponent();
        // No keyboard, so the guide names no shortcuts.
        var guide = UserGuide.Load(
            id => throw new InvalidOperationException($"The phone's guide names a shortcut: {id}"), GuideResource);
        foreach (var topic in guide.Topics)
            Topics.Children.Add(Row(topic.Title, () => open(topic.Title, Page(topic.Title, [.. UserGuidePage.Build(topic)]))));
        Topics.Children.Add(Row("About Excise", () => open("About Excise", About(open))));
    }

    private static ScrollViewer About(Action<string, Control> open)
    {
        var about = new AboutWindowViewModel();
        var components = new StackPanel();
        foreach (var package in about.Packages.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase))
        {
            var title = $"{package.Id} {package.Version}";
            components.Children.Add(Row(title, () => open(title, Page(title, [.. LicensePage.Build(package, openUrl: null)]))));
        }
        return Page("About Excise",
            new TextBlock { Text = $"{about.AppName} {about.AppVersion}", FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = about.Copyright, TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = about.ProjectUrl, TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = "Excise is made with these. Tap one for its license.", TextWrapping = TextWrapping.Wrap },
            components);
    }

    private static ScrollViewer Page(string title, params Control[] content)
    {
        var body = new StackPanel { Spacing = 12 };
        body.Classes.Add("dialog-body");
        body.Children.Add(UserGuidePage.Heading(title, "dialog-title", level: 1));
        body.Children.AddRange(content);
        return new ScrollViewer { Content = body, HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    private static Button Row(string title, Action open)
    {
        var row = new Button
        {
            Content = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center },
        };
        AutomationProperties.SetName(row, title);
        row.Classes.Add("toolbar-button");
        row.Classes.Add("sheet-row");
        row.Click += (_, _) => open();
        return row;
    }
}
