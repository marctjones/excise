using System.Collections.Generic;
using Excise.Core.Encryption;

namespace Excise.App.Services;

/// <summary>
/// The user-facing reading of a document's <c>/P</c> mask (#2086): which restrictions it imposes, in
/// words, and the mask the Security dialog's checkboxes stand for. One list drives the status-bar lock,
/// the enablement of Document &gt; Remove Restrictions… and its confirmation text, so the three cannot
/// disagree about what a document restricts.
/// </summary>
/// <remarks>
/// Everything is read through <see cref="PdfPermissions.Allows"/>, never by comparing the raw value
/// with -4: a writer may store the same all-allowed bits unsigned (pdfium's <c>bug_644.pdf</c> has
/// <c>P = 4092</c>) or with reserved bits cleared. Bit 10 (extract for accessibility) is not listed and
/// has no checkbox: ISO 32000-2 Table 22 deprecates it, readers ignore it, and writers set it.
/// </remarks>
internal static class DocumentRestrictions
{
    /// <summary>
    /// What <paramref name="permissions"/> denies, as short phrases ("printing", "copying text and
    /// images", …), in menu order. Empty when nothing a user would notice is restricted.
    /// </summary>
    public static IReadOnlyList<string> Denied(PdfPermissions permissions)
    {
        var denied = new List<string>(7);
        if (!permissions.Allows(DocumentAction.Print))
            denied.Add("printing");
        else if (!permissions.Allows(DocumentAction.PrintHighQuality))
            denied.Add("high-quality printing");
        if (!permissions.Allows(DocumentAction.Extract))
            denied.Add("copying text and images");
        if (!permissions.Allows(DocumentAction.ModifyContents))
            denied.Add("changing the content");
        if (!permissions.Allows(DocumentAction.Annotate))
            denied.Add("adding comments");
        if (!permissions.Allows(DocumentAction.FillForms))
            denied.Add("filling in forms");
        if (!permissions.Allows(DocumentAction.AssembleDocument))
            denied.Add("rearranging pages");
        return denied;
    }

    /// <summary>
    /// <see cref="Denied"/> as one or two words each ("printing", "copying", …), for the status bar's
    /// notice (#2409), in the same order.
    /// </summary>
    public static IReadOnlyList<string> DeniedShort(PdfPermissions permissions)
    {
        var denied = new List<string>(7);
        if (!permissions.Allows(DocumentAction.Print))
            denied.Add("printing");
        else if (!permissions.Allows(DocumentAction.PrintHighQuality))
            denied.Add("full-quality printing");
        if (!permissions.Allows(DocumentAction.Extract))
            denied.Add("copying");
        if (!permissions.Allows(DocumentAction.ModifyContents))
            denied.Add("editing");
        if (!permissions.Allows(DocumentAction.Annotate))
            denied.Add("comments");
        if (!permissions.Allows(DocumentAction.FillForms))
            denied.Add("forms");
        if (!permissions.Allows(DocumentAction.AssembleDocument))
            denied.Add("page changes");
        return denied;
    }

    /// <summary>Whether <paramref name="permissions"/> restricts anything <see cref="Denied"/> lists.</summary>
    public static bool Restricts(PdfPermissions permissions) => Denied(permissions).Count > 0;

    /// <summary>"Printing, copying text and images and adding comments": the list as one phrase.</summary>
    public static string Describe(IReadOnlyList<string> denied)
    {
        if (denied.Count == 0)
            return string.Empty;
        var text = denied.Count == 1
            ? denied[0]
            : string.Join(", ", System.Linq.Enumerable.Take(denied, denied.Count - 1)) + " and " + denied[^1];
        return char.ToUpperInvariant(text[0]) + text[1..];
    }
}

/// <summary>
/// The Security dialog's permission checkboxes (#2086), one per Table 22 bit a user can grant. Built
/// from a document's own <c>/P</c>; <see cref="ToRawValue"/> clears bits from the all-allowed -4, never
/// builds up from 0, so the reserved bits and bit 10 stay set as the spec requires of a writer.
/// </summary>
internal readonly record struct PermissionChoices(
    bool Print,
    bool PrintHighQuality,
    bool Copy,
    bool Modify,
    bool Annotate,
    bool FillForms,
    bool Assemble)
{
    public static PermissionChoices AllAllowed { get; } = new(true, true, true, true, true, true, true);

    /// <summary>The checkbox state for <paramref name="permissions"/>, bit by bit.</summary>
    public static PermissionChoices From(PdfPermissions permissions)
    {
        var bits = unchecked((uint)permissions.RawValue);
        bool Bit(int oneBased) => (bits & (1u << (oneBased - 1))) != 0;
        return new PermissionChoices(
            Print: Bit(3),
            PrintHighQuality: Bit(12),
            Copy: Bit(5),
            Modify: Bit(4),
            Annotate: Bit(6),
            FillForms: Bit(9),
            Assemble: Bit(11));
    }

    /// <summary>The <c>/P</c> value these choices stand for: -4 with each unchecked bit cleared.</summary>
    public int ToRawValue()
    {
        var bits = unchecked((uint)PdfPermissions.AllAllowed.RawValue);
        void Clear(bool allowed, int oneBased)
        {
            if (!allowed)
                bits &= ~(1u << (oneBased - 1));
        }
        Clear(Print, 3);
        Clear(Modify, 4);
        Clear(Copy, 5);
        Clear(Annotate, 6);
        Clear(FillForms, 9);
        Clear(Assemble, 11);
        Clear(PrintHighQuality, 12);
        return unchecked((int)bits);
    }
}
