using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Excise.Core.Safety;

namespace Excise.App.ViewModels;

/// <summary>What the app says about the findings of <see cref="SafetyScanner"/>.</summary>
internal static class SafetyWords
{
    /// <summary>
    /// Excise doesn't do this, neither by itself nor after a click. It can't say so of a program that is attached,
    /// which the user can save, of what stands before or after the PDF, or of data that is only too large.
    /// </summary>
    /// <param name="finding">What the scan found.</param>
    /// <param name="hasXfa">The scripts of an XFA form do run, though in Excise's own interpreter.</param>
    internal static bool IsBlocked(SafetyFinding finding, bool hasXfa) => finding.Kind switch
    {
        SafetyFindingKind.ProgramStartsByItself or SafetyFindingKind.LinkStartsProgram
            or SafetyFindingKind.AddressContactedByItself or SafetyFindingKind.FileOpensByItself
            or SafetyFindingKind.NetworkFileByItself or SafetyFindingKind.ContentFromElsewhere
            or SafetyFindingKind.FormReadsOutsideFile or SafetyFindingKind.ActionLoop => true,
        SafetyFindingKind.AttackScript or SafetyFindingKind.ScriptActsByItself => !hasXfa,
        _ => false,
    };

    /// <summary>The signs of an attack. The same program or address behind a click as well is no news.</summary>
    internal static List<SafetyFinding> Suspicious(IEnumerable<SafetyFinding> findings) =>
        [.. findings.Where(f => f.Level == SafetyLevel.Suspicious).DistinctBy(f => f.Detail.Length == 0 ? f.Kind.ToString() : f.Detail)];

    /// <summary>Everything that was found, for Details.</summary>
    internal static string Details(IReadOnlyList<SafetyFinding> findings, bool hasXfa)
    {
        var suspicious = Suspicious(findings).ToLookup(f => IsBlocked(f, hasXfa), f => f.Text);
        var text = new SafetyText();
        text.Section(Strings.BlockedFindings, [.. suspicious[true]]);
        text.Section(Strings.NotBlockedFindings, [.. suspicious[false]]);
        text.Section(Strings.DamagedFindings, Texts(SafetyLevel.Damaged));
        text.Section(Strings.AlsoInTheFile, Texts(SafetyLevel.Note));
        text.Paragraph(suspicious[false].Any() ? Strings.BeCarefulWithTheFile : Strings.AnotherProgramMayNotBlockThis);
        return text.ToString();

        List<string> Texts(SafetyLevel level) => [.. findings.Where(f => f.Level == level).Select(f => f.Text)];
    }
}

/// <summary>A dialog's text of paragraphs and lists with a heading.</summary>
internal sealed class SafetyText
{
    private readonly StringBuilder _text = new();

    internal void Paragraph(string line)
    {
        if (_text.Length > 0)
            _text.AppendLine();
        _text.AppendLine(line);
    }

    /// <summary>Nothing when there are no <paramref name="lines"/>.</summary>
    internal void Section(string title, List<string> lines)
    {
        if (lines.Count == 0)
            return;
        Paragraph(title + ":");
        foreach (var line in lines)
            _text.AppendLine("• " + line);
    }

    public override string ToString() => _text.ToString().TrimEnd();
}
