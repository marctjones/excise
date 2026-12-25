using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Excise.App.Models;

namespace Excise.App.Controls;

/// <summary>Shows a topic of the <see cref="UserGuide"/>, in its window and in the phone's Help.</summary>
internal static class UserGuidePage
{
    // Set, so a line with a shortcut from another font is no taller than its neighbours.
    private const double LineHeight = 20;

    /// <summary>The topic without its title.</summary>
    internal static IEnumerable<Control> Build(UserGuideTopic topic) => topic.Blocks.Select(block => (Control)(block.Kind switch
    {
        UserGuideBlockKind.Heading => Heading(block.Text, "settings-section", level: 2),
        UserGuideBlockKind.Bullet => Item("•", block),
        UserGuideBlockKind.Step => Item($"{block.Number}.", block),
        _ => Text(block),
    }));

    internal static TextBlock Heading(string text, string style, int level)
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
}
