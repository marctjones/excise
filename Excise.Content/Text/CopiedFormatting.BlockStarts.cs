namespace Excise.Content.Text;

/// <summary>Which lines of a page start a paragraph, heading, list item or footnote of their own.</summary>
internal static partial class CopiedFormatting
{
    /// <summary>
    /// Asks the rules in <see cref="Rules"/> whether a line can belong to the paragraph that starts at
    /// <paramref name="first"/> and holds every line up to the one before <paramref name="at"/>.
    /// </summary>
    private sealed class BlockStart(string text, Style[] styles, List<Line> lines, int first, int at)
    {
        /// <summary>
        /// In this order: the first rule that knows decides. True starts a new block, false goes on with the
        /// paragraph, and null leaves it to the next rule. A line that no rule knows goes on.
        /// </summary>
        private static readonly Func<BlockStart, bool?>[] Rules =
        [
            rule => rule.HalfOfABrokenWord(),
            rule => rule.HeaderOrFooter(),
            rule => rule.BesideTheText(),
            rule => rule.TableItemNoteOrColumn(),
            rule => rule.ParagraphTag(),
            rule => rule.ListMarker(),
            rule => rule.OtherSize(),
            rule => rule.TextAfterABoldHeading(),
            rule => rule.TextAfterAListItem(),
            rule => rule.TableRowOrTurnedText(),
            rule => rule.SetInTheMiddle(),
            rule => rule.SameSignAsTheFirstLine(),
            rule => rule.NextFootnote(),
            rule => rule.Clause(),
            rule => rule.MoreRoomAbove(),
            rule => rule.FirstLineSetIn(),
        ];

        private readonly Line _start = lines[first];
        private readonly Line _previous = lines[at - 1];
        private readonly Line _line = lines[at];
        private bool? _isFull;

        /// <summary>The line before had no room left for the first word of this one.</summary>
        private bool IsFull => _isFull ??= ReachesMargin(lines, at - 1, _line);

        /// <summary>The paragraph has only its first line so far.</summary>
        private bool IsSecondLine => at - 1 == first;

        private bool WordsGoOn => RunsOn(text, _previous, text[_line.Start]);

        public bool Decide()
        {
            foreach (var rule in Rules)
                if (rule(this) is { } starts) return starts;
            return false;
        }

        private static bool? StartsIf(bool condition) => condition ? true : null;

        private bool? HalfOfABrokenWord() => _line.IsMidWord ? IsTopOfColumn(_previous, _line) : null;

        private bool? HeaderOrFooter() => StartsIf(_line.IsRunning || _previous.IsRunning);

        /// <summary>As a note in the margin is. A selection can start with the end of a line.</summary>
        private bool? BesideTheText() => StartsIf(_line.Upright && _previous.Upright
            && ((at > 1 && _line.Right < _previous.Left) || _line.Left > _previous.Right));

        private bool? TableItemNoteOrColumn() => StartsIf(_line.AfterTable || _line.InTable != _previous.InTable
            || _line.Item != null || _line.StartsWithNote || IsTopOfColumn(_previous, _line));

        private bool? ParagraphTag() =>
            GoesOnInTag(text, lines, at - 1, _line) ? false : StartsIf(EndsWithTag(text, _previous, _line, text[_line.Start]));

        /// <summary>
        /// Three digits are a page or section number that a wrapped line happens to start with ("at / 708. Because"),
        /// and a letter that is not part of a list is a name ("Smith / v. Jones", "by / J. Smith").
        /// </summary>
        private bool? ListMarker() => StartsIf(TextSelectionEngine.TryGetListMarker(text[_line.Start.._line.End], out var marker)
            && marker.Count(char.IsDigit) < 3 && !(marker.EndsWith('.') && char.IsLetter(marker[0])));

        private bool? OtherSize() => StartsIf(!SameSize(_previous, _line));

        /// <summary>A heading that fills its line (#2799).</summary>
        private bool? TextAfterABoldHeading() =>
            StartsIf(IsBold(_previous) && !IsBold(_line) && !IsBoldAt(_line.Start) && !WordsGoOn);

        private bool IsBold(Line line) =>
            Enumerable.Range(line.Start, line.End - line.Start).All(c => char.IsWhiteSpace(text[c]) || IsBoldAt(c));

        private bool IsBoldAt(int c) => styles[c].Font?.Bold == true;

        /// <summary>Text back at the margin after the indented lines of a list item, unless only its first line is set in (#2797).</summary>
        private bool? TextAfterAListItem()
        {
            if (_start.Item == null || IsOnlyFirstLineSetIn()) return null;
            var isHanging = _previous.Left > _start.Left + 0.5 * _start.Size;
            return StartsIf(_line.Left < _start.Left + (isHanging ? 0.3 : -0.5) * _start.Size);
        }

        private bool IsOnlyFirstLineSetIn()
        {
            if (!(_start.Left - _line.Left > 0.8 * _line.Size)) return false;
            return IsSecondLine
                ? ReachesMargin(lines, first, _line) && !EndsSentence(text, _start)
                : Math.Abs(_line.Left - _previous.Left) < 0.3 * _line.Size;
        }

        /// <summary>The rules below read the places of upright lines, so here the gap alone decides.</summary>
        private bool? TableRowOrTurnedText() => _line.InTable || !_previous.Upright || !_line.Upright ? _line.AfterGap : null;

        /// <summary>As a heading is. Words selected from inside a line start further right too.</summary>
        private bool? SetInTheMiddle() =>
            StartsIf(Math.Abs(_line.Left - _previous.Left) > 10 * _line.Size && (at > 1 || _line.Left > _previous.Left));

        private bool? SameSignAsTheFirstLine() => StartsIf(SignOf(_start) is { } sign && sign == SignOf(_line));

        /// <summary>A sign before each of several entries, such as the x of a ticked box.</summary>
        private char? SignOf(Line line)
        {
            if (line.End - line.Start <= 2 || text[line.Start + 1] != ' ') return null;
            var sign = text[line.Start];
            return sign is 'x' or 'X' || !char.IsLetterOrDigit(sign) ? sign : null;
        }

        private bool? NextFootnote() =>
            StartsIf(NoteOf(text, _start) is { } note && NoteOf(text, _line) == note + 1 && EndsSentence(text, _previous));

        /// <summary>"(2)" also starts a wrapped line that refers to a clause ("set forth in paragraph / (2) are met").</summary>
        private bool? Clause() => StartsIf(HasClauseNumber(text, _line)
            && (!IsFull || EndsSentence(text, _previous)
                || (!IsSecondLine && _line.Left > _previous.Left + 0.5 * _line.Size)
                || (FollowsClause(text, _start, _line) && Math.Abs(_line.Left - _start.Left) < 0.3 * _line.Size)));

        private bool? MoreRoomAbove()
        {
            var usual = UsualRoom();
            var extra = _line.HasRaised || (IsFull && WordsGoOn) ? 0.5 : 0.25;
            if (_previous.Baseline - _line.Baseline > usual + extra * _line.Size) return true;
            // Wide line spacing all through is no gap.
            return StartsIf(_line.AfterGap && !(IsFull && usual < 3 * _line.Size));
        }

        /// <summary>From one line to the next, before and after this place. Infinite when no line beside it can tell.</summary>
        private double UsualRoom()
        {
            var above = IsSecondLine ? double.PositiveInfinity : lines[at - 2].Baseline - _previous.Baseline;
            return at + 1 < lines.Count && lines[at + 1] is var next && next.Upright && SameSize(_line, next) && !IsTopOfColumn(_line, next)
                ? Math.Min(above, _line.Baseline - next.Baseline) : above;
        }

        /// <summary>In text without room between its paragraphs.</summary>
        private bool? FirstLineSetIn() => StartsIf(IsFull && IsIndented(text, lines, first, at));
    }
}
