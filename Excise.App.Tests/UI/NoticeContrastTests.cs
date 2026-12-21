using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using AwesomeAssertions;
using FluentAvalonia.Styling;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2442: the notices float over the page (#1646), so what sits behind their text can be
/// anything the document draws. Every notice ground must be opaque, and its title and message
/// text must meet WCAG AA (4.5:1) on it, in light and dark. Fluent's own informational ground
/// is 50% grey in light and 3% white in dark: white text over a white page.
/// </summary>
public sealed class NoticeContrastTests
{
    private static readonly string[] Severities = ["Informational", "Success", "Warning", "Error"];

    public static IEnumerable<object[]> Themes() => [["Light"], ["Dark"]];

    [FixedAvaloniaTheory(Timeout = 30000)]
    [MemberData(nameof(Themes))]
    public void EveryNoticeGround_IsOpaque_AndItsTextMeetsAA(string themeName)
    {
        var theme = themeName == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        // The app's order: Application.Resources (our brushes) before the theme's styles.
        var appBrushes = new global::Avalonia.Markup.Xaml.Styling.ResourceInclude(new Uri("avares://Excise.App/"))
        { Source = new Uri("avares://Excise.App/Styles/Brushes.axaml") };
        var fluent = new FluentAvaloniaTheme();

        Color Resolve(string key)
        {
            object? value = null;
            var found = appBrushes.TryGetResource(key, theme, out value) || fluent.TryGetResource(key, theme, out value);
            found.Should().BeTrue($"{key} must resolve in {themeName}");
            return value switch
            {
                ISolidColorBrush brush => brush.Color,
                Color color => color,
                _ => throw new InvalidOperationException($"{key} is {value?.GetType().Name}"),
            };
        }

        Resolve("InfoBarSuccessSeverityBackgroundBrush").Should().Be(Resolve("InfoBarInformationalSeverityBackgroundBrush"),
            "three grounds (Marc, 2026-12-21): success shares the neutral ground; only warnings and errors are coloured");

        foreach (var severity in Severities)
        {
            var ground = Resolve($"InfoBar{severity}SeverityBackgroundBrush");
            ground.A.Should().Be(255, $"the {severity} notice floats over the page in {themeName}, so page content must not show through");

            foreach (var textKey in new[] { "InfoBarTitleForeground", "InfoBarMessageForeground" })
            {
                var text = Over(Resolve(textKey), ground);
                ContrastRatio(text, ground).Should().BeGreaterThanOrEqualTo(4.5,
                    $"{textKey} on the {severity} notice in {themeName} ({text} on {ground}) must meet WCAG AA");
            }
        }
    }

    private static Color Over(Color top, Color bottom)
    {
        var a = top.A / 255.0;
        byte Mix(byte t, byte b) => (byte)Math.Round(t * a + b * (1 - a));
        return Color.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
    }

    private static double ContrastRatio(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
    }
}
