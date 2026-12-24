using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent2;
using AwesomeAssertions;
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
    private static readonly string[] Severities = ["", "Warning", "Error"];

    public static IEnumerable<object[]> Themes() => [["Light"], ["Dark"]];

    [FixedAvaloniaTheory(Timeout = 30000)]
    [MemberData(nameof(Themes))]
    public void EveryNoticeGround_IsOpaque_AndItsTextMeetsAA(string themeName)
    {
        var theme = themeName == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        // The app's order: Application.Resources (our brushes) before the theme's styles.
        var appBrushes = new global::Avalonia.Markup.Xaml.Styling.ResourceInclude(new Uri("avares://Excise.App.Shared/"))
        { Source = new Uri("avares://Excise.App.Shared/Styles/Brushes.axaml") };
        var fluent = new Fluent2Theme();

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

        foreach (var severity in Severities)
        {
            var ground = Resolve($"Notice{severity}GroundBrush");
            ground.A.Should().Be(255, $"the {severity} notice floats over the page in {themeName}, so page content must not show through");

            // Styles/NoticeBar.axaml writes in TextPrimaryBrush, which is this colour of the theme.
            var text = Over(Resolve("TextFillColorPrimary"), ground);
            ContrastRatio(text, ground).Should().BeGreaterThanOrEqualTo(4.5,
                $"text on the {severity} notice in {themeName} ({text} on {ground}) must meet WCAG AA");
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
