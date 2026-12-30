namespace Excise.Content.Text;

/// <summary>
/// Copying with every line as it is on the page. It looks for no tables, lists or paragraphs, because it is also what
/// is copied when looking for them fails (#2861).
/// </summary>
internal static partial class CopiedFormatting
{
    private static (string Html, string Rtf, string Text) BuildAsOnPage(IReadOnlyList<CopiedPart> parts)
    {
        parts = parts.Select(WithStrayLettersInPlace).ToList();
        var blocks = parts.SelectMany(LinesAsOnPage).ToList();
        return (Html(blocks), Rtf(blocks), string.Join('\n', parts.Select(part => part.Text)));
    }

    /// <summary>A page's lines, in a new paragraph after each gap.</summary>
    private static List<Block> LinesAsOnPage(CopiedPart part)
    {
        var text = part.Text;
        var styles = Look(part).Styles;
        var blocks = new List<Block>();
        List<Run>? open = null;
        var afterGap = false;
        for (int start = 0, end; start <= text.Length; start = end + 1)
        {
            end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;
            var (from, to) = (start, end);
            while (from < to && char.IsWhiteSpace(text[from])) from++;
            while (to > from && char.IsWhiteSpace(text[to - 1])) to--;
            if (from == to)
            {
                afterGap = true;
                continue;
            }
            // Words taken from inside a line keep the spaces that were selected with them.
            if (start == 0 && end == text.Length) (from, to) = (start, end);

            if (open == null || afterGap)
            {
                Close();
                open = [];
            }
            else
            {
                open.Add(LineBreak);
            }
            AppendWords(open, text, styles, from, to);
            afterGap = false;
        }
        Close();
        return blocks;

        // The page end is no gap of its own.
        void Close()
        {
            if (open != null) blocks.Add(new Paragraph(open, HasRightToLeft(open), AfterGap: blocks.Count > 0));
        }
    }
}
