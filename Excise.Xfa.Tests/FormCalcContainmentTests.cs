using AwesomeAssertions;
using Xunit;
using Excise.TestSupport;

namespace Excise.Xfa.Tests;

/// <summary>
/// #1570: scripts run when a form is opened, or a field is filled (#2029, #2690), and nowhere else.
/// Redaction, save, print-copy creation and every command but <c>fill-form</c> must never execute one,
/// and nothing outside the XFA layout may reach the interpreter. This reads the sources, so a new caller fails here and has to be argued for.
/// </summary>
public class FormCalcContainmentTests
{
    /// <summary>Core, what is built on it, and the libraries that were folders of Core until 3.55.0.</summary>
    private static readonly string[] EveryProject =
    [
        "Excise.Core", "Excise.Cli", "Excise.App", "Excise.Rendering", "Excise.Avalonia", "Excise.Redaction",
        "Excise.Commands", "Excise.Signatures", "Excise.Interchange", "Excise.Validation", "Excise.Authoring",
        "Excise.Assembly", "Excise.HiddenContent", "Excise.Unredact", "Excise.Safety",
        "Excise.Objects", "Excise.Fonts", "Excise.Content", "Excise.Xfa",
        "Excise.Drawing", "Excise.Annotations", "Excise.Forms", "Excise.Attachments",
    ];

    private static IEnumerable<(string Path, string Text)> Sources(params string[] roots)
    {
        foreach (var root in roots)
        {
            var dir = TestRepoLayout.FindDirectory(root);
            Assert.SkipWhen(dir == null, TestRepoLayout.AbsenceReason("source tree", root));
            foreach (var file in Directory.EnumerateFiles(dir!, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                    continue;
                yield return (file, File.ReadAllText(file));
            }
        }
    }

    [Fact]
    public void OnlyTheXfaScriptRunnerReachesTheInterpreter()
    {
        var offenders = Sources(EveryProject)
            .Where(s => s.Text.Contains("FormCalcInterpreter", StringComparison.Ordinal)
                        && !s.Path.Contains($"{Path.DirectorySeparatorChar}FormCalc{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && Path.GetFileName(s.Path) != "XfaScripts.cs")
            .Select(s => s.Path).ToList();
        offenders.Should().BeEmpty();
    }

    [Fact]
    public void OnlyApplyXfaLayoutRunsScripts()
    {
        var offenders = Sources(EveryProject)
            .Where(s => s.Text.Contains("XfaScripts.Run(", StringComparison.Ordinal)
                        && Path.GetFileName(s.Path) is not ("PdfXfaLayout.cs" or "XfaScripts.cs"))
            .Select(s => s.Path).ToList();
        offenders.Should().BeEmpty();
    }

    /// <summary>#2690: a field's change, click, exit and validate scripts run when that field is filled, and at no other time.</summary>
    [Fact]
    public void OnlyFillingAFieldRunsItsEventScripts()
    {
        var offenders = Sources(EveryProject)
            .Where(s => (s.Text.Contains("XfaScripts.RunEvent(", StringComparison.Ordinal)
                         || s.Text.Contains("XfaScripts.RunCheck(", StringComparison.Ordinal)
                         || s.Text.Contains("PdfXfaLayout.MergeForEvents(", StringComparison.Ordinal))
                        && Path.GetFileName(s.Path) != "XfaDynamicFill.cs")
            .Select(s => s.Path).ToList();
        offenders.Should().BeEmpty();
    }

    [Fact]
    public void RedactionAndSaveDoNotLayOutForms()
    {
        var offenders = Sources(
                "Excise.Redaction", "Excise.HiddenContent", "Excise.Unredact", "Excise.Content/Text",
                "Excise.Core/Writing", "Excise.Objects/IO", "Excise.Objects/Primitives", "Excise.Assembly", "Excise.Authoring")
            .Where(s => Path.GetFileName(s.Path) != "HiddenContentCleaner.cs") // has to lay a form out to see what it hides
            .Where(s => s.Text.Contains("ApplyXfaLayout", StringComparison.Ordinal) || s.Text.Contains("Relayout(", StringComparison.Ordinal))
            .Select(s => s.Path).ToList();
        offenders.Should().BeEmpty("layout runs scripts, and only opening (or filling) a document may do that");
    }

    /// <summary>
    /// #2029 (XFA Phase 3 S2): <c>fill-form</c> fills a dynamic XFA form, which needs the form laid out first,
    /// exactly as opening it in the GUI does (its scripts included). That one command
    /// handler is the only command-line caller; every other command (redact, text, render, info...) still
    /// never lays out a form and so never runs a script.
    /// </summary>
    [Fact]
    public void OnlyFillFormLaysOutFormsOnTheCommandLine()
    {
        var offenders = Sources("Excise.Cli")
            .Where(s => s.Text.Contains("ApplyXfaLayout", StringComparison.Ordinal)
                        && Path.GetFileName(s.Path) != "FormMutationHandler.cs")
            .Select(s => s.Path).ToList();
        offenders.Should().BeEmpty("layout runs scripts; on the command line only fill-form may lay out a form (#2029)");
        var handler = Sources("Excise.Cli").Single(s => Path.GetFileName(s.Path) == "FormMutationHandler.cs");
        System.Text.RegularExpressions.Regex.Matches(handler.Text, @"ApplyXfaLayout\(").Count.Should().Be(1,
            "fill-form lays the form out once, before it sets any value");
    }

    [Fact]
    public void OnlyTheFillPathLaysAFormOutAgain()
    {
        var offenders = Sources(EveryProject)
            .Where(s => s.Text.Contains("PdfXfaLayout.Relayout(", StringComparison.Ordinal)
                        && Path.GetFileName(s.Path) is not ("XfaDynamicFill.cs" or "XfaFormWork.cs"))
            .Select(s => s.Path).ToList();
        offenders.Should().BeEmpty(
            "a re-layout runs scripts and is part of filling a field (#2029) or of reopening a form excise saved, " +
            "inside ApplyXfaLayout (#2031)");
    }
}
