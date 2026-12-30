using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Controls;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.Views;
using ReactiveUI;
using Xunit;
using Excise.App.ViewModels;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2454: an on/off toolbar control must expose its state to assistive technology (the
/// automation Toggle pattern), not only draw it with the <c>active</c> class.
/// </summary>
[Collection("AvaloniaTests")]
public class ToolbarToggleAccessibilityTests
{
    [FixedAvaloniaFact]
    public async Task EveryToolbarToggle_IsAToggleButton_WhosePeerReportsTheViewModelState()
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow(new InMemorySettingsStore()) { DataContext = vm, Width = 1600, Height = 900 };
        window.Show();
        try
        {
            await KeyboardTestHelpers.FlushDispatcherAsync();
            vm.AnnotationTools.IsAnnotationToolbarVisible = true;
            vm.FormFields.IsFormsToolbarVisible = true;
            await KeyboardTestHelpers.FlushDispatcherAsync();

            var rows = new[] { "ToolbarActionsPanel", "AnnotationToolbarPanel", "FormsToolbarBorder" }
                .Select(name => window.FindControl<Control>(name)!)
                .ToList();
            var buttons = rows.SelectMany(row => row.GetVisualDescendants().OfType<Button>()).ToList();

            buttons.Where(b => b.Classes.Contains("toggle")).Should().OnlyContain(b => b is ToolbarToggleButton,
                "a button drawn as a toggle must also be announced as one");
            var toggles = buttons.OfType<ToolbarToggleButton>().ToList();
            toggles.Count.Should().BeGreaterThanOrEqualTo(22, "the sidebar, the tools, Annotate, Redact, 15 annotation tools and Form Authoring");

            foreach (var toggle in toggles)
            {
                var peer = ControlAutomationPeer.CreatePeerForElement(toggle);
                var provider = peer.GetProvider<IToggleProvider>();
                provider.Should().NotBeNull($"{toggle.Name} must expose the Toggle pattern");
                var expected = toggle.Classes.Contains(ToolbarToggleButton.ActiveClass) ? ToggleState.On : ToggleState.Off;
                provider!.ToggleState.Should().Be(expected, $"{toggle.Name}: the announced state is the drawn state");
            }

            var annotate = window.FindControl<ToolbarToggleButton>("ToolbarAnnotateButton")!;
            ControlAutomationPeer.CreatePeerForElement(annotate).GetProvider<IToggleProvider>()!
                .ToggleState.Should().Be(ToggleState.On, "the Annotation toolbar is showing");
            var annotateIcon = annotate.GetVisualDescendants().OfType<PathIcon>().First();
            var iconWhenOn = annotateIcon.Data;
            iconWhenOn.Should().NotBeNull();
            vm.AnnotationTools.IsAnnotationToolbarVisible = false;
            await KeyboardTestHelpers.FlushDispatcherAsync();
            ControlAutomationPeer.CreatePeerForElement(annotate).GetProvider<IToggleProvider>()!
                .ToggleState.Should().Be(ToggleState.Off);
            annotateIcon.Data.Should().NotBeNull().And.NotBeSameAs(iconWhenOn,
                "#2535: the state is drawn by a filled icon too, not by colour alone");
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public void Click_RunsTheCommand_ButLeavesTheStateToTheViewModel()
    {
        var ran = 0;
        var button = new ToolbarToggleButton { Command = ReactiveCommand.Create(() => { ran++; }) };
        var window = new Window { Content = button };
        window.Show();
        try
        {
            button.IsChecked.Should().BeFalse();
            ControlAutomationPeer.CreatePeerForElement(button).GetProvider<IToggleProvider>()!.Toggle();

            ran.Should().Be(1, "assistive technology toggles through the command");
            button.IsChecked.Should().BeFalse("only the view model's binding may change the state; a refused command must not leave the button on");
            button.Classes.Should().NotContain(ToolbarToggleButton.ActiveClass);

            button.IsChecked = true;
            button.Classes.Should().Contain(ToolbarToggleButton.ActiveClass, "the drawn state follows IsChecked");
        }
        finally
        {
            window.Close();
        }
    }
}
