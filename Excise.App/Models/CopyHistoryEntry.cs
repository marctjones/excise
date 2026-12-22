using System;
using System.Globalization;
using Excise.Core.Primitives;

namespace Excise.App.Models;

/// <summary>One text copied from the open document, as the Copy History pane lists it (#2540).</summary>
/// <param name="Text">Exactly what was put on the clipboard.</param>
/// <param name="PageNumber">The page it was copied from, 1-based.</param>
/// <param name="CopiedAt">Local time of the copy.</param>
internal sealed record CopyHistoryEntry(string Text, int PageNumber, DateTime CopiedAt)
{
    private const int PreviewLength = 200;

    /// <summary>
    /// The start of the text. Hidden bidi and invisible controls are spelled out here only, so they
    /// cannot disguise what was copied (#1205); <see cref="Text"/> keeps them.
    /// </summary>
    public string PreviewText { get; } = UnicodeTextSafety.EscapeForDisplay(Shorten(Text));

    public string PageText => string.Create(CultureInfo.CurrentCulture, $"Page {PageNumber}");

    public string TimeText => CopiedAt.ToString("t", CultureInfo.CurrentCulture);

    public bool HasUnicodeNotice => UnicodeTextSafety.ContainsPotentiallyMisleadingControl(Text);

    public string UnicodeNotice => !HasUnicodeNotice ? string.Empty
        : UnicodeTextSafety.ContainsBidiControl(Text) ? "Contains bidirectional formatting controls"
        : "Contains invisible Unicode controls";

    /// <summary>What a screen reader says for the row.</summary>
    public string AutomationName =>
        HasUnicodeNotice ? $"{PreviewText}, {PageText}, {TimeText}, {UnicodeNotice}" : $"{PreviewText}, {PageText}, {TimeText}";

    private static string Shorten(string text)
    {
        if (text.Length <= PreviewLength)
            return text;
        // Never half of a surrogate pair.
        var length = char.IsHighSurrogate(text[PreviewLength - 1]) ? PreviewLength - 1 : PreviewLength;
        return string.Concat(text.AsSpan(0, length), "…");
    }
}
