using System.Text;

namespace Excise.Core.Xfa;

/// <summary>
/// #2878: an entry as the keystrokes that make it, for a <c>change</c> script that reads <c>xfa.event.change</c>.
/// Forms write these scripts for one letter at a time and refuse a letter by emptying <c>change</c>. Excise
/// runs the scripts of an entry when it is finished, so it goes through the entry again: what is no longer there
/// is taken out, and then each new letter is typed where it stands.
/// </summary>
internal sealed class XfaTyping
{
    private int _start;
    private int _end;

    /// <summary>The field's text before this keystroke.</summary>
    public string Text { get; private set; } = "";

    /// <summary>What the keystroke puts in, which a script may replace. Empty when it only takes text out.</summary>
    public string Change { get; set; } = "";

    /// <summary>The part of <see cref="Text"/> the keystroke replaces.</summary>
    public int Start
    {
        get => _start;
        set
        {
            _start = Math.Clamp(value, 0, Text.Length);
            _end = Math.Max(_start, _end);
        }
    }

    public int End
    {
        get => _end;
        set
        {
            _end = Math.Clamp(value, 0, Text.Length);
            _start = Math.Min(_start, _end);
        }
    }

    /// <summary>The field's text after this keystroke, with what a script made of it so far.</summary>
    public string NewText => string.Concat(Text.AsSpan(0, _start), Change, Text.AsSpan(_end));

    /// <summary>Go through the entry, calling <paramref name="key"/> for each keystroke. Returns the text that is left.</summary>
    public string Replay(string from, string to, Action key)
    {
        var same = from.AsSpan().CommonPrefixLength(to);
        if (same > 0 && char.IsHighSurrogate(from[same - 1]))
            same--;
        var tail = 0;
        while (tail < Math.Min(from.Length, to.Length) - same && from[^(tail + 1)] == to[^(tail + 1)])
            tail++;
        if (tail > 0 && char.IsLowSurrogate(from[^tail]))
            tail--;

        Text = from;
        var caret = same;
        if (from.Length - tail > same)
            Press("", same, from.Length - tail);
        foreach (var letter in to[same..^tail].EnumerateRunes())
            Press(letter.ToString(), caret, caret);
        return Text;

        void Press(string change, int start, int end)
        {
            (Change, _start, _end) = (change, start, end);
            key();
            // A script that refuses a letter often moves the cursor to the start as well. The person has typed the
            // next letter already, so it goes on where it was.
            caret = Change.Length == 0 ? Math.Min(start, NewText.Length) : _start + Change.Length;
            Text = NewText;
        }
    }
}
