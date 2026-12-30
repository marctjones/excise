using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Xunit;
using Excise.App.Tests.Utilities;

namespace Excise.App.Tests.UI;

/// <summary>
/// #1021 — the annotation display controls, exercised through the real window
/// rather than by calling the view model directly.
///
/// <para><b>Why through the window.</b> A view-model property that nothing binds
/// to is a setting the user cannot reach, and this repo has shipped exactly that
/// twice: <c>view.toggleAnnotations</c> went unregistered and failed two release
/// gates after t0 was green, and <c>verify-lazy-startup.sh</c> was wired into
/// nothing — twice. Asserting on the view model alone would reproduce that class
/// of bug rather than catch it.</para>
///
/// <para>So each control is checked end to end: a menu item exists, it carries
/// the automation id, its command is bound and executes, and executing it moves
/// the property the viewer is bound to.</para>
/// </summary>
public class AnnotationDisplayControlTests : IDisposable
{
    // #1768: every test here opened a window and never closed it -- 9 across
    // the file (4 Controls() theory rows + 5 facts) -- which is exactly the
    // #706 leak ShownWindowTracker exists to close, including on failure.
    private readonly ShownWindowTracker _windows = new();

    public void Dispose() => _windows.Dispose();

    private (MainWindow Window, MainWindowViewModel Vm) Open()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1280, Height = 900 });
        window.UpdateLayout();
        return (window, vm);
    }

    private static MenuItem? FindMenuItem(MainWindow w, string name) =>
        w.GetLogicalDescendants().OfType<MenuItem>().FirstOrDefault(m => m.Name == name);

    public static TheoryData<string, string> Controls() => new()
    {
        { "ViewCommentAnnotationsMenuItem",      "view.toggleCommentAnnotations" },
        { "ViewFieldAndLinkAnnotationsMenuItem", "view.toggleFieldAndLinkAnnotations" },
        { "ViewHighlightFormFieldsMenuItem",     "view.toggleFormFieldHighlighting" },
        { "ViewAnnotationAuditMenuItem",         "view.toggleAnnotationAuditMode" },
        { "ViewExtendedContentMenuItem",         "view.toggleExtendedContent" },
    };

    [FixedAvaloniaTheory]
    [MemberData(nameof(Controls))]
    public void EachDisplayControl_ExistsAndItsCommandExecutes(string menuName, string commandId)
    {
        var (window, _) = Open();

        var item = FindMenuItem(window, menuName);
        item.Should().NotBeNull($"{menuName} must exist in the View menu — a setting with no menu " +
                                "item is one the user cannot reach");
        item!.Command.Should().NotBeNull($"{menuName} must have a bound command");
        item.Command!.CanExecute(null).Should().BeTrue($"{menuName}'s command must be executable");

        var id = Excise.App.Automation.CommandAccessibility.GetCommandId(item);
        id.Should().Be(commandId,
            "the automation id is how scripting and accessibility reach this control");
    }

    [FixedAvaloniaFact]
    public void TheTwoVisibilityGroupsToggleIndependently()
    {
        var (window, vm) = Open();

        vm.PageDisplay.AreCommentAnnotationsVisible.Should().BeTrue("comments show by default");
        vm.PageDisplay.AreFieldAndLinkAnnotationsVisible.Should().BeTrue("fields and links show by default");

        FindMenuItem(window, "ViewCommentAnnotationsMenuItem")!.Command!.Execute(null);
        vm.PageDisplay.AreCommentAnnotationsVisible.Should().BeFalse("the comments toggle must move its own property");
        vm.PageDisplay.AreFieldAndLinkAnnotationsVisible.Should().BeTrue(
            "hiding comments must NOT hide form fields — that separation is the whole point of two groups");

        FindMenuItem(window, "ViewFieldAndLinkAnnotationsMenuItem")!.Command!.Execute(null);
        vm.PageDisplay.AreFieldAndLinkAnnotationsVisible.Should().BeFalse();
        vm.PageDisplay.AreCommentAnnotationsVisible.Should().BeFalse("and the two must not interfere in the other direction");
    }

    [FixedAvaloniaFact]
    public void TheChromeControlsAreOffByDefault()
    {
        var (_, vm) = Open();

        // The load-bearing half of both decisions. Audit mode draws what no
        // conforming viewer shows; the field tint is ink nothing in the file
        // asks for. A redaction tool must open a document showing the page as
        // it really is.
        vm.PageDisplay.IsAnnotationAuditModeEnabled.Should().BeFalse(
            "audit mode reveals annotations the file marks Hidden — never a default");
        vm.PageDisplay.AreFormFieldsHighlighted.Should().BeFalse(
            "field highlighting is viewer chrome — never a default");
    }

    [FixedAvaloniaFact]
    public void TheChromeControlsToggleWhenInvoked()
    {
        var (window, vm) = Open();

        FindMenuItem(window, "ViewAnnotationAuditMenuItem")!.Command!.Execute(null);
        vm.PageDisplay.IsAnnotationAuditModeEnabled.Should().BeTrue();

        FindMenuItem(window, "ViewHighlightFormFieldsMenuItem")!.Command!.Execute(null);
        vm.PageDisplay.AreFormFieldsHighlighted.Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public void TheViewerControlIsBoundToEveryDisplayProperty()
    {
        // Without this, the toggles would move view-model state that never
        // reaches the renderer — the setting "does nothing" while every
        // view-model assertion passes.
        var (window, vm) = Open();
        var viewer = window.GetLogicalDescendants().OfType<PdfViewerControl>().FirstOrDefault();
        viewer.Should().NotBeNull("the window must host a PdfViewerControl");

        vm.PageDisplay.AreCommentAnnotationsVisible = false;
        vm.PageDisplay.AreFieldAndLinkAnnotationsVisible = false;
        vm.PageDisplay.IsAnnotationAuditModeEnabled = true;
        vm.PageDisplay.AreFormFieldsHighlighted = true;
        window.UpdateLayout();

        viewer!.ShowCommentAnnotations.Should().BeFalse("ShowCommentAnnotations must be bound");
        viewer.ShowFieldAndLinkAnnotations.Should().BeFalse("ShowFieldAndLinkAnnotations must be bound");
        viewer.RevealHiddenAnnotations.Should().BeTrue("RevealHiddenAnnotations must be bound");
        viewer.HighlightFormFields.Should().BeTrue("HighlightFormFields must be bound");
    }

    [FixedAvaloniaFact]
    public async Task RedactAnnotations_AreReportedAndNeverApplied()
    {
        // #1021 decision 5. A /Redact annotation marks a region somebody
        // INTENDED to redact (§12.5.6.23). It is an instruction to a processor,
        // and applying someone else's marks is destructive and irreversible —
        // so excise reports the count and does nothing else. That is the
        // project's "surface, don't guess" carrier policy: the reviewer learns
        // the marks exist and decides.
        var (_, vm) = Open();

        vm.RedactAnnotationCount.Should().Be(0, "no document is open");
        vm.RedactAnnotationNotice.Should().BeNull(
            "null rather than an empty string, so a binding can hide the whole notice");

        const string fixtureRelativePath = "test-pdfs/pdfium/redact_annot.pdf";
        var path = ResolveFixture(fixtureRelativePath);
        Assert.SkipWhen(path == null,
            Excise.TestSupport.TestRepoLayout.AbsenceReason("PDFium corpus fixture", fixtureRelativePath));

        // AWAIT it. Blocking with GetAwaiter().GetResult() here deadlocks: the
        // headless test occupies the UI thread while LoadDocumentAsync tries to
        // marshal its continuation back to it. The symptom is a testhost sitting
        // at ~0% CPU forever, which looks exactly like the #894 vstest hang and
        // is not.
        await vm.LoadDocumentAsync(path!);

        vm.RedactAnnotationCount.Should().BeGreaterThan(0,
            "the fixture carries a /Redact annotation and the reviewer must be told");
        vm.RedactAnnotationNotice.Should().NotBeNull()
            .And.Subject.As<string>().Should().Contain("does not apply them",
                "the notice must say excise will NOT act on the marks — that is the decision");
    }

    /// <summary>
    /// Repository fixture lookup. Delegates to the ONE shared locator
    /// (<see cref="Excise.TestSupport.TestRepoLayout"/>), which reaches the MAIN
    /// checkout from a git worktree by reading the worktree's <c>.git</c> file.
    /// This used to walk upward from <c>AppContext.BaseDirectory</c> bounded at 8
    /// (#1527/#1525).
    /// </summary>
    private static string? ResolveFixture(string rel) =>
        Excise.TestSupport.TestRepoLayout.FindFile(rel);
}
