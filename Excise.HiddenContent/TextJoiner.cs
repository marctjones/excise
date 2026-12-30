using System.Text;
using Excise.Content.Text;
using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

/// <summary>Puts glyphs back together as text: a space for a gap, a line break for a new line.</summary>
internal sealed class TextJoiner(int maxLength = TextJoiner.MaxLength)
{
    internal const int MaxLength = 2000;

    private readonly StringBuilder _text = new();
    private PdfRectangle _last;
    private bool _full;

    /// <returns>What comes before the glyph: a line break, a space, or null when it goes on with a word.</returns>
    public char? Add(string text, PdfRectangle cell, bool spaceBefore)
    {
        char? before = null;
        if (_text.Length > 0)
        {
            var height = Math.Max(cell.Height, 1);
            if (Math.Abs(cell.Bottom - _last.Bottom) > height * 0.7)
                before = '\n';
            else if (spaceBefore || cell.Left - _last.Right > height * LetterGeometry.WordGapEmFraction || cell.Right < _last.Left - height)
                before = ' ';
        }
        _last = cell;
        if (_full)
            return before;
        if (before is { } separator)
            _text.Append(separator);
        if (_text.Length + text.Length > maxLength)
        {
            _text.Append('…');
            _full = true;
            return before;
        }
        _text.Append(text);
        return before;
    }

    public override string ToString() => _text.ToString();
}
