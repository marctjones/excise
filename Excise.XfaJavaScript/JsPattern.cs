using System.Globalization;

namespace Excise.XfaJavaScript;

/// <summary>What one step of a pattern does. The numbers it needs are in <see cref="JsPatternStep"/>.</summary>
internal enum JsPatternKind : byte
{
    /// <summary>The pattern, or the inside of a look-ahead, has matched.</summary>
    Done,
    Char,
    Set,
    /// <summary>As many of one set as there are, from A to B; gives them back one by one.</summary>
    Run,
    /// <summary>Go on, and try A when that fails.</summary>
    Try,
    GoTo,
    /// <summary>Note the position in register A.</summary>
    Mark,
    LineStart,
    LineEnd,
    WordEdge,
    NotWordEdge,
    /// <summary>The text group A matched, again.</summary>
    Again,
    /// <summary>Look ahead with the steps after this one, then go on at A.</summary>
    Ahead,
    NotAhead,
    /// <summary>Set the count in register A to nothing.</summary>
    LoopStart,
    /// <summary>Decide on another round: the loop's numbers are in <see cref="JsPatternStep.Loop"/>.</summary>
    Loop,
    LoopEnter,
    LoopEnd,
}

internal readonly record struct JsPatternStep(JsPatternKind Kind, int A = 0, int B = 0, JsCharSet? Set = null, JsPatternLoop? Loop = null);

/// <param name="Count">The register with the rounds so far; the one after it has where the round began.</param>
/// <param name="Exit">Where to go on when it ends.</param>
/// <param name="FirstGroup">The groups inside, which each round forgets.</param>
internal sealed record JsPatternLoop(int Min, int Max, bool Greedy, int Count, int Exit, int FirstGroup, int LastGroup);

/// <summary>
/// A regular expression of ECMAScript 5.1, with what browsers and Acrobat also accept (its annex B). Read once into steps for
/// <see cref="JsPatternMatcher"/>, which counts each one toward the script's limits. .NET's own regular expressions
/// can't: they stop on a clock only, and differ from JavaScript in loops, groups and letters.
/// </summary>
internal sealed class JsPattern
{
    private const int MaxNesting = 100;

    private readonly string _text;
    private readonly List<JsPatternStep> _steps = [];
    private int _pos;
    private int _groupsRead;
    private int _depth;

    private JsPattern(string source, string flags)
    {
        Source = _text = source;
        foreach (var flag in flags)
        {
            if (flag is 'd' or 's' or 'u' or 'v' or 'y') throw new JsRefuseException($"pattern flag '{flag}'");
            if (flag is not ('g' or 'i' or 'm') || flags.IndexOf(flag) != flags.LastIndexOf(flag))
                throw new JsSyntaxException($"Invalid pattern flags '{flags}'", 0);
        }
        Global = flags.Contains('g');
        IgnoreCase = flags.Contains('i');
        Multiline = flags.Contains('m');

        Groups = CountGroups();
        Registers = 2 * (Groups + 1);
        var pattern = ReadChoice();
        if (_pos < _text.Length) throw Error("Unmatched ')'");
        Emit(pattern);
        Add(new JsPatternStep(JsPatternKind.Done));
        Steps = [.. _steps];
    }

    public string Source { get; }
    public bool Global { get; }
    public bool IgnoreCase { get; }
    public bool Multiline { get; }

    /// <summary>The groups in parentheses, without the whole match.</summary>
    public int Groups { get; }

    /// <summary>Numbers a match keeps: start and end of the match and each group, then two for each loop.</summary>
    public int Registers { get; private set; }

    public JsPatternStep[] Steps { get; }

    /// <summary>Throws <see cref="JsSyntaxException"/> when it is no pattern, and <see cref="JsRefuseException"/> for a part left out.</summary>
    public static JsPattern Read(string source, string flags) => new(source, flags);

    /// <summary>The pattern as a script would write it, for one made from text.</summary>
    public string Written()
    {
        if (Source.Length == 0) return "(?:)";
        if (Source.AsSpan().IndexOfAny("/\n\r\u2028\u2029") < 0) return Source;
        var text = new System.Text.StringBuilder();
        var inClass = false;
        for (var i = 0; i < Source.Length; i++)
        {
            var c = Source[i];
            var escaped = c == '\\' && i + 1 < Source.Length;
            if (escaped) c = Source[++i];
            else if (c == '[') inClass = true;
            else if (c == ']') inClass = false;
            text.Append(c switch
            {
                '\n' => "\\n",
                '\r' => "\\r",
                '\u2028' => "\\u2028",
                '\u2029' => "\\u2029",
                '/' when !inClass || escaped => "\\/",
                _ => escaped ? "\\" + c : c.ToString(),
            });
        }
        return text.ToString();
    }

    // Reading ----------------------------------------------------------------------------------

    private abstract record Node;
    private sealed record One(char Char) : Node;
    private sealed record OneOf(JsCharSet Set) : Node;
    private sealed record Edge(JsPatternKind Kind) : Node;
    private sealed record Again(int Group) : Node;
    private sealed record InOrder(List<Node> Parts) : Node;
    private sealed record Choice(List<Node> Ways) : Node;
    private sealed record Group(int Number, Node Inside) : Node;
    private sealed record Ahead(bool Not, Node Inside) : Node;
    private sealed record Repeat(Node Body, int Min, int Max, bool Greedy, int FirstGroup, int LastGroup) : Node;

    private bool More => _pos < _text.Length;

    private bool Take(char c)
    {
        if (!More || _text[_pos] != c) return false;
        _pos++;
        return true;
    }

    private bool Take(string s)
    {
        if (string.CompareOrdinal(_text, _pos, s, 0, s.Length) != 0) return false;
        _pos += s.Length;
        return true;
    }

    private JsSyntaxException Error(string message) => new($"{message} in the pattern /{(_text.Length > 60 ? _text[..60] + "…" : _text)}/", _pos);

    /// <summary>How many groups there are has to be known before the first \1 is read.</summary>
    private int CountGroups()
    {
        var count = 0;
        var inClass = false;
        for (var i = 0; i < _text.Length; i++)
        {
            switch (_text[i])
            {
                case '\\': i++; break;
                case '[': inClass = true; break;
                case ']': inClass = false; break;
                case '(' when !inClass && (i + 1 == _text.Length || _text[i + 1] != '?'): count++; break;
            }
        }
        return count;
    }

    private Node ReadChoice()
    {
        if (++_depth > MaxNesting) throw new JsRefuseException("pattern nested too deep");
        var ways = new List<Node>();
        do ways.Add(ReadInOrder());
        while (Take('|'));
        _depth--;
        return ways.Count == 1 ? ways[0] : new Choice(ways);
    }

    private Node ReadInOrder()
    {
        var parts = new List<Node>();
        while (More && _text[_pos] is not ('|' or ')'))
        {
            var groups = _groupsRead;
            var part = ReadOne();
            parts.Add(ReadRepeat(part, groups + 1));
        }
        return parts.Count == 1 ? parts[0] : new InOrder(parts);
    }

    private Node ReadRepeat(Node body, int firstGroup)
    {
        int min, max;
        if (Take('*')) (min, max) = (0, int.MaxValue);
        else if (Take('+')) (min, max) = (1, int.MaxValue);
        else if (Take('?')) (min, max) = (0, 1);
        else if (!TakeBounds(out min, out max)) return body;
        if (body is Edge) throw Error("Nothing to repeat");
        if (min > max) throw Error("Numbers out of order");
        return new Repeat(body, min, max, Greedy: !Take('?'), firstGroup, _groupsRead);
    }

    /// <summary><c>{2}</c>, <c>{2,}</c> or <c>{2,4}</c>. Any other brace is the character itself.</summary>
    private bool TakeBounds(out int min, out int max)
    {
        min = max = 0;
        var start = _pos;
        if (Take('{') && TakeWhole(out min))
        {
            max = min;
            if (Take(',') && !TakeWhole(out max)) max = int.MaxValue;
            if (Take('}')) return true;
        }
        _pos = start;
        return false;
    }

    private bool TakeWhole(out int number)
    {
        var start = _pos;
        long value = 0;
        while (More && char.IsAsciiDigit(_text[_pos])) value = Math.Min(value * 10 + (_text[_pos++] - '0'), int.MaxValue);
        number = (int)value;
        return _pos > start;
    }

    private Node ReadOne()
    {
        var c = _text[_pos++];
        switch (c)
        {
            case '^': return new Edge(JsPatternKind.LineStart);
            case '$': return new Edge(JsPatternKind.LineEnd);
            case '.': return new OneOf(JsCharSet.NotLineEnd);
            case '[': return new OneOf(ReadClass());
            case '(': return ReadGroup();
            case '\\': return ReadEscape();
            case '*' or '+' or '?':
                throw Error("Nothing to repeat");
            case '{':
                _pos--;
                if (TakeBounds(out _, out _)) throw Error("Nothing to repeat");
                _pos++;
                return new One(c);
            default: return new One(c);
        }
    }

    private Node ReadGroup()
    {
        Node group;
        if (Take("?:")) group = ReadChoice();
        else if (Take("?=")) group = new Ahead(false, ReadChoice());
        else if (Take("?!")) group = new Ahead(true, ReadChoice());
        else if (More && _text[_pos] == '?')
            throw Take("?<") ? new JsRefuseException("a pattern that looks behind or names a group") : Error("Invalid group");
        else
        {
            var number = ++_groupsRead;
            group = new Group(number, ReadChoice());
        }
        if (!Take(')')) throw Error("Missing ')'");
        return group;
    }

    private Node ReadEscape()
    {
        if (!More) throw Error("\\ at the end");
        var c = _text[_pos];
        if (c is 'b' or 'B')
        {
            _pos++;
            return new Edge(c == 'b' ? JsPatternKind.WordEdge : JsPatternKind.NotWordEdge);
        }
        if (c is >= '1' and <= '9')
        {
            var start = _pos;
            TakeWhole(out var group);
            if (group <= Groups) return new Again(group);
            _pos = start;
        }
        return TakeSet(out var set) ? new OneOf(set) : new One(ReadCharEscape(inClass: false));
    }

    /// <summary><c>\d</c> and its like, after the backslash.</summary>
    private bool TakeSet(out JsCharSet set)
    {
        var c = _text[_pos];
        set = char.ToLowerInvariant(c) switch
        {
            'd' => JsCharSet.Digit,
            'w' => JsCharSet.Word,
            's' => JsCharSet.Space,
            _ => null!,
        };
        if (set == null || c > 'z') return false;
        if (char.IsAsciiLetterUpper(c)) set = new JsCharSet(set.Ranges(opposite: false), negated: true);
        _pos++;
        return true;
    }

    /// <summary>One character written with a backslash, which has been read. A letter without a meaning is itself.</summary>
    private char ReadCharEscape(bool inClass)
    {
        var c = _text[_pos++];
        switch (c)
        {
            case 't': return '\t';
            case 'n': return '\n';
            case 'v': return '\v';
            case 'f': return '\f';
            case 'r': return '\r';
            case 'b' when inClass: return '\b';
            case 'c':
                if (More && char.IsAsciiLetter(_text[_pos])) return (char)(_text[_pos++] % 32);
                if (inClass && More && (char.IsAsciiDigit(_text[_pos]) || _text[_pos] == '_')) return (char)(_text[_pos++] % 32);
                _pos--; // the backslash itself, and then a c
                return '\\';
            case 'x': return TakeHex(2, out var two) ? two : c;
            case 'u': return TakeHex(4, out var four) ? four : c;
            case >= '0' and <= '7':
                var value = c - '0';
                for (var i = 0; i < 2 && More && _text[_pos] is >= '0' and <= '7' && value * 8 + (_text[_pos] - '0') <= 255; i++)
                    value = value * 8 + (_text[_pos++] - '0');
                return (char)value;
            default: return c;
        }
    }

    private bool TakeHex(int digits, out char value)
    {
        value = '\0';
        if (_pos + digits > _text.Length || !_text.AsSpan(_pos, digits).ToString().All(char.IsAsciiHexDigit)) return false;
        value = (char)int.Parse(_text.AsSpan(_pos, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        _pos += digits;
        return true;
    }

    private JsCharSet ReadClass()
    {
        var negated = Take('^');
        var ranges = new List<(char, char)>();
        while (!Take(']'))
        {
            var from = ReadClassPart(ranges);
            if (_pos + 1 >= _text.Length || _text[_pos] != '-' || _text[_pos + 1] == ']')
            {
                if (from is { } single) ranges.Add((single, single));
                continue;
            }
            _pos++;
            var to = ReadClassPart(ranges);
            if (from is { } a && to is { } b)
            {
                if (a > b) throw Error("Range out of order");
                ranges.Add((a, b));
                continue;
            }
            // [\d-x]: no range, so the dash is one of the characters.
            ranges.Add(('-', '-'));
            if ((from ?? to) is { } other) ranges.Add((other, other));
        }
        return new JsCharSet(ranges, negated);
    }

    /// <summary>One character of a class; null for a set such as <c>\d</c>, which is added to <paramref name="ranges"/>.</summary>
    private char? ReadClassPart(List<(char, char)> ranges)
    {
        if (!More) throw Error("Missing ']'");
        if (!Take('\\')) return _text[_pos++];
        if (!More) throw Error("\\ at the end");
        if (!TakeSet(out var set)) return ReadCharEscape(inClass: true);
        ranges.AddRange(set.Ranges(opposite: false));
        return null;
    }

    // Writing the steps --------------------------------------------------------------------------

    private int Add(JsPatternStep step)
    {
        _steps.Add(step);
        return _steps.Count - 1;
    }

    private void Emit(Node node)
    {
        switch (node)
        {
            case One one:
                Add(new JsPatternStep(JsPatternKind.Char, IgnoreCase ? JsCharSet.Fold(one.Char) : one.Char));
                break;
            case OneOf one:
                Add(new JsPatternStep(JsPatternKind.Set, Set: one.Set));
                break;
            case Edge edge:
                Add(new JsPatternStep(edge.Kind));
                break;
            case Again again:
                Add(new JsPatternStep(JsPatternKind.Again, again.Group));
                break;
            case InOrder all:
                foreach (var part in all.Parts) Emit(part);
                break;
            case Choice choice:
                EmitChoice(choice);
                break;
            case Group group:
                Add(new JsPatternStep(JsPatternKind.Mark, 2 * group.Number));
                Emit(group.Inside);
                Add(new JsPatternStep(JsPatternKind.Mark, 2 * group.Number + 1));
                break;
            case Ahead ahead:
                var kind = ahead.Not ? JsPatternKind.NotAhead : JsPatternKind.Ahead;
                var look = Add(default);
                Emit(ahead.Inside);
                Add(new JsPatternStep(JsPatternKind.Done));
                _steps[look] = new JsPatternStep(kind, _steps.Count);
                break;
            case Repeat repeat:
                EmitRepeat(repeat);
                break;
        }
    }

    private void EmitChoice(Choice choice)
    {
        var ends = new List<int>();
        for (var i = 0; i < choice.Ways.Count; i++)
        {
            var last = i == choice.Ways.Count - 1;
            var other = last ? -1 : Add(default);
            Emit(choice.Ways[i]);
            if (last) break;
            ends.Add(Add(default));
            _steps[other] = new JsPatternStep(JsPatternKind.Try, _steps.Count);
        }
        foreach (var end in ends) _steps[end] = new JsPatternStep(JsPatternKind.GoTo, _steps.Count);
    }

    private void EmitRepeat(Repeat repeat)
    {
        if (repeat.Greedy && repeat.Body is One or OneOf)
        {
            var set = repeat.Body is OneOf { Set: var many } ? many : new JsCharSet([(((One)repeat.Body).Char, ((One)repeat.Body).Char)], negated: false);
            Add(new JsPatternStep(JsPatternKind.Run, repeat.Min, repeat.Max, set));
            return;
        }
        var count = Registers;
        Registers += 2;
        Add(new JsPatternStep(JsPatternKind.LoopStart, count));
        var decide = Add(default);
        var enter = Add(default);
        Emit(repeat.Body);
        var end = Add(default);
        var loop = new JsPatternLoop(repeat.Min, repeat.Max, repeat.Greedy, count, _steps.Count, repeat.FirstGroup, repeat.LastGroup);
        _steps[decide] = new JsPatternStep(JsPatternKind.Loop, Loop: loop);
        _steps[enter] = new JsPatternStep(JsPatternKind.LoopEnter, Loop: loop);
        _steps[end] = new JsPatternStep(JsPatternKind.LoopEnd, decide, Loop: loop);
    }
}
