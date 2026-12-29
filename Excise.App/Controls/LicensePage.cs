using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Excise.App.ViewModels;

namespace Excise.App.Controls;

/// <summary>Shows a shipped component's license, in the About window and in the phone's Help.</summary>
internal static class LicensePage
{
    /// <summary>All but the component's name.</summary>
    internal static List<Control> Build(ThirdPartyPackage pkg, Action<string?>? openUrl)
    {
        var content = new List<Control>();
        if (!string.IsNullOrEmpty(pkg.LicenseName))
            content.Add(Help(UiText.Format(Strings.License, pkg.LicenseName)));

        if (!string.IsNullOrEmpty(pkg.Copyright))
            content.Add(Help(pkg.Copyright));

        if (!string.IsNullOrEmpty(pkg.Description))
            content.Add(new TextBlock
            {
                Text = pkg.Description,
                TextWrapping = TextWrapping.Wrap,
            });

        if (openUrl != null && !string.IsNullOrEmpty(pkg.Url))
        {
            var btn = new Button
            {
                Content = pkg.Url,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            btn.Click += (_, _) => openUrl(pkg.Url);
            content.Add(btn);
        }

        // #831: the verbatim texts themselves, not links to them.
        foreach (var text in pkg.Texts)
        {
            content.Add(new TextBlock
            {
                Text = text.Title,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            });
            content.Add(new TextBox
            {
                Text = text.Read(),
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Consolas, Menlo, Monaco, monospace"),
                FontSize = 11,
                MaxHeight = 320,
            });
        }
        return content;
    }

    // Secondary text takes the shared help style (token colour, platform size)
    // instead of fading with Opacity (#2006).
    internal static TextBlock Help(string text)
    {
        var block = new TextBlock { Text = text };
        block.Classes.Add("help");
        return block;
    }
}
