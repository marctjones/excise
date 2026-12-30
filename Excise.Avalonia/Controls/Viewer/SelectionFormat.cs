using System;
using System.Collections.Generic;
using Excise.Content.Text;

namespace Excise.Avalonia.Controls;

/// <summary>The formatted version of a finished selection, made when it is asked for (#2621).</summary>
internal static class SelectionFormat
{
    public static Func<FormattedSelection> For(IReadOnlyList<CopiedPart> parts, WhitespaceMode mode) => () =>
    {
        var (html, rtf, text) = CopiedFormatting.Build(parts, readLayout: mode == WhitespaceMode.Smart);
        return new FormattedSelection(html, rtf, text);
    };
}
