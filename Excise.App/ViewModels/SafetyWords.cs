using System.Collections.Generic;
using System.Linq;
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
    internal static FindingsDialogViewModel Details(IReadOnlyList<SafetyFinding> findings, bool hasXfa)
    {
        var suspicious = Suspicious(findings).ToLookup(f => IsBlocked(f, hasXfa), f => f.Text);
        var dialog = new FindingsDialogViewModel(Strings.WhatExciseFound)
        {
            Note = suspicious[false].Any() ? Strings.BeCarefulWithTheFile : Strings.AnotherProgramMayNotBlockThis,
        };
        dialog.Add(Strings.BlockedFindings, [.. suspicious[true]]);
        dialog.Add(Strings.NotBlockedFindings, [.. suspicious[false]]);
        dialog.Add(Strings.DamagedFindings, Texts(SafetyLevel.Damaged));
        dialog.Add(Strings.AlsoInTheFile, Texts(SafetyLevel.Note));
        return dialog;

        List<string> Texts(SafetyLevel level) => [.. findings.Where(f => f.Level == level).Select(f => f.Text)];
    }
}
