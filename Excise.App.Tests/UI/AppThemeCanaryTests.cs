using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Themes.Fluent2;
using AwesomeAssertions;
using Excise.App.Controls;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Canary for the app's REAL theme load path. The headless host boots a bare TestApp that never
/// loads <see cref="Fluent2Theme"/>, so #593 shipped an app that died in its theme's constructor
/// while every headless test stayed green.
/// </summary>
[Collection("AvaloniaTests")]
public class AppThemeCanaryTests
{
    [FixedAvaloniaFact]
    public void Fluent2Theme_TheAppsRealTheme_Constructs()
    {
        var construct = () => new Fluent2Theme();
        construct.Should().NotThrow(
            "App.axaml instantiates Fluent2Theme at startup; if this throws, the shipped app cannot launch at all");
    }

    /// <summary>
    /// #2445: the theme before this one had no ContextMenu theme, so every right-click menu opened with
    /// zero size in the shipped app while the headless menu tests passed on the test host's plain
    /// FluentTheme.
    /// </summary>
    [FixedAvaloniaFact]
    public void AppTheme_GivesContextMenusATemplate()
    {
        new Fluent2Theme().TryGetResource(typeof(ContextMenu), ThemeVariant.Light, out var value)
            .Should().BeTrue("a ContextMenu without a control theme has no template and opens with zero size");
        // The Fluent 2 theme for the type only points at the one that holds the template.
        var themes = new List<ControlTheme>();
        for (var theme = value as ControlTheme; theme != null; theme = theme.BasedOn)
            themes.Add(theme);
        themes.SelectMany(t => t.Setters).OfType<Setter>()
            .Should().Contain(s => s.Property == TemplatedControl.TemplateProperty);
    }

    /// <summary>The app's own control has a template from the app's styles, or notices would not show.</summary>
    [FixedAvaloniaFact]
    public void AppStyles_GiveNoticesATemplate()
    {
        var appStyles = new StyleInclude(new Uri("avares://Excise.App.Shared/"))
        { Source = new Uri("avares://Excise.App.Shared/Styles/Controls.axaml") };

        appStyles.TryGetResource(typeof(NoticeBar), ThemeVariant.Light, out var value).Should().BeTrue();
        value.Should().BeOfType<ControlTheme>().Which.Setters.OfType<Setter>()
            .Should().Contain(s => s.Property == TemplatedControl.TemplateProperty);
    }
}
