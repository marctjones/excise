using System.Text;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.HiddenContent;

/// <summary>Puts glyphs back together as text: a space for a gap, a line break for a new line.</summary>
internal sealed class TextJoiner
{
    internal const int MaxLength = 2000;

    private readonly StringBuilder _text = new();
    private PdfRectangle _last;
    private bool _full;

    public void Add(string text, PdfRectangle cell, bool spaceBefore)
    {
        if (_full)
            return;
        if (_text.Length > 0)
        {
            var height = Math.Max(cell.Height, 1);
            if (Math.Abs(cell.Bottom - _last.Bottom) > height * 0.7)
                _text.Append('\n');
            else if (spaceBefore || cell.Left - _last.Right > height * LetterGeometry.WordGapEmFraction || cell.Right < _last.Left - height)
                _text.Append(' ');
        }
        _last = cell;
        if (_text.Length + text.Length > MaxLength)
        {
            _text.Append('…');
            _full = true;
            return;
        }
        _text.Append(text);
    }

    public override string ToString() => _text.ToString();
}
