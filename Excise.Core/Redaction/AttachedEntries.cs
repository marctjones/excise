using System.Text;
using System.Text.RegularExpressions;
using static Excise.Core.Redaction.AttachedText;

namespace Excise.Core.Redaction;

/// <summary>
/// Takes whole entries out of an attached JSON, XML, HTML or CSV file where cutting only the term would show it:
/// <c>applicant_na_</c>, <c>&lt;func&gt;</c> or half a web address can be completed by anyone who knows the
/// pattern. Text in sentences is left for <see cref="AttachedText"/>, which cuts only the term.
/// </summary>
internal static partial class AttachedEntries
{
    /// <summary>How deep JSON and XML may be nested; a deeper file is read as plain text or loose tags.</summary>
    internal const int MaxDepth = 256;

    internal delegate List<(int Start, int End)> Finder(string shown);

    private readonly record struct Edit(int Start, int End, string Replacement);

    /// <param name="text">The file.</param>
    /// <param name="syntax">How it is written.</param>
    /// <param name="isValid">Whether it is well formed JSON or XML.</param>
    /// <param name="terms">Where a piece of text holds a term.</param>
    /// <param name="values">Where it holds a redacted amount or date, written its own way.</param>
    internal static (string Text, int Entries) Remove(string text, Syntax syntax, bool isValid, Finder terms, Finder values)
    {
        var edits = syntax switch
        {
            Syntax.Json when isValid => new Json(text, terms, values).Edits(),
            Syntax.Markup or Syntax.Html => new Markup(text, syntax == Syntax.Html, terms, values).Edits(),
            Syntax.Csv => Cells(text, terms, values),
            _ => [],
        };
        if (edits.Count == 0) return (text, 0);
        var kept = new StringBuilder(text.Length);
        var at = 0;
        foreach (var edit in edits)
        {
            kept.Append(text, at, edit.Start - at).Append(edit.Replacement);
            at = edit.End;
        }
        return (kept.Append(text, at, text.Length - at).ToString(), edits.Count);
    }

    [GeneratedRegex(@"(?:[a-z][a-z0-9+.-]*://|www\.|mailto:)[^\s<>""'\\|(){}\[\]]+|[\w.+-]+@[\w-]+(?:\.[\w-]+)+", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    /// <summary>The web and mail addresses in <paramref name="shown"/> that hold a term, also one written with percent codes.</summary>
    internal static List<(int Start, int End)> Addresses(string shown, bool isCsv, Finder terms) =>
        Address().Matches(shown)
            .Select(m => (m.Index, Value: isCsv && m.Value.IndexOfAny([',', ';']) is var end and >= 0 ? m.Value[..end] : m.Value))
            .Select(a => (a.Index, Value: a.Value.TrimEnd('.', ',', ';', ':', '!', '?')))
            .Where(a => terms(a.Value).Count > 0 || (a.Value.Contains('%') && terms(Uri.UnescapeDataString(a.Value)).Count > 0))
            .Select(a => (a.Index, a.Index + a.Value.Length)).ToList();

    /// <summary>
    /// Would cutting the term leave part of a code? One word in which letters or digits stay, such as
    /// <c>applicant_name</c>. A sentence isn't one, and neither is a value that is the term and nothing else.
    /// </summary>
    private static bool ShowsTerm(string shown, Finder terms, Finder values, bool isCode = false)
    {
        var spans = terms(shown);
        if (spans.Count == 0 || (!isCode && shown.Trim().Any(char.IsWhiteSpace))) return false;
        spans = [.. spans, .. values(shown)]; // 300 in 300.00 goes with the whole amount
        return Enumerable.Range(0, shown.Length)
            .Any(i => char.IsLetterOrDigit(shown[i]) && !spans.Any(s => i >= s.Start && i < s.End));
    }

    // ───────────────────────── CSV ─────────────────────────

    /// <summary>A cell with a code in it goes empty, so every other cell stays in its column.</summary>
    private static List<Edit> Cells(string text, Finder terms, Finder values)
    {
        var firstLine = text.AsSpan()[..(text.AsSpan().IndexOfAny('\r', '\n') is var end and >= 0 ? end : text.Length)];
        var separator = ',';
        foreach (var other in ";\t")
            if (firstLine.Count(other) > firstLine.Count(separator)) separator = other;

        var edits = new List<Edit>();
        for (var at = 0; at <= text.Length; at++)
        {
            var start = at;
            if (at < text.Length && text[at] == '"')
            {
                for (at++; at < text.Length; at++)
                {
                    if (text[at] != '"') continue;
                    if (at + 1 < text.Length && text[at + 1] == '"') at++;
                    else break;
                }
            }
            while (at < text.Length && text[at] != separator && text[at] is not ('\r' or '\n')) at++;
            var cell = text[start..at].Trim().Trim('"').Replace("\"\"", "\"");
            if (ShowsTerm(cell, terms, values)) edits.Add(new(start, at, ""));
        }
        return edits;
    }

    // ───────────────────────── JSON ─────────────────────────

    /// <summary>Reads a file that is known to be valid JSON.</summary>
    private sealed class Json(string text, Finder terms, Finder values)
    {
        private readonly List<Edit> _edits = [];
        private int _at;

        internal List<Edit> Edits()
        {
            SkipSpace();
            var start = _at;
            if (ReadValue()) _edits.Add(new(start, _at, "null"));
            return _edits;
        }

        /// <summary>Moves past a value and says whether it has to go whole. Inside it, entries go one by one.</summary>
        private bool ReadValue()
        {
            var start = _at;
            switch (text[_at])
            {
                case '{': ReadObject(); return false;
                case '[': ReadArray(); return false;
                case '"': return ShowsTerm(ReadString(), terms, values);
                default:
                    while (_at < text.Length && text[_at] is not (',' or ']' or '}') && !char.IsWhiteSpace(text[_at])) _at++;
                    // A number, true, false or null can't lose a part, and can't be empty either.
                    var literal = text[start.._at];
                    return terms(literal).Count > 0 || values(literal).Count > 0;
            }
        }

        private void ReadObject()
        {
            _at++;
            var members = new List<(int Start, int End, bool Goes)>();
            while (SkipSpace() != '}')
            {
                if (text[_at] == ',') { _at++; continue; }
                int start = _at, edits = _edits.Count;
                var goes = terms(ReadString()).Count > 0;
                SkipSpace();
                _at++; // the colon
                SkipSpace();
                goes |= ReadValue();
                if (goes) _edits.RemoveRange(edits, _edits.Count - edits);
                if (goes) _edits.Add(new(start, _at, ""));
                members.Add((start, _at, goes));
            }
            _at++;

            // A member takes the comma after it along, and the last ones the comma before them.
            var lastKept = members.FindLastIndex(m => !m.Goes);
            for (var i = 0; i < members.Count; i++)
            {
                if (!members[i].Goes) continue;
                var index = _edits.FindLastIndex(e => e.Start == members[i].Start && e.End == members[i].End);
                _edits[index] = i < lastKept
                    ? new(members[i].Start, members[i + 1].Start, "")
                    : new(i == 0 ? members[i].Start : members[i - 1].End, members[i].End, "");
            }
        }

        private void ReadArray()
        {
            _at++;
            while (SkipSpace() != ']')
            {
                if (text[_at] == ',') { _at++; continue; }
                var start = _at;
                // Its place stays: what follows in the list may be counted.
                if (ReadValue()) _edits.Add(new(start, _at, text[start] == '"' ? "\"\"" : "null"));
            }
            _at++;
        }

        private string ReadString()
        {
            var start = ++_at;
            while (text[_at] != '"') _at += text[_at] == '\\' ? 2 : 1;
            return Read(text[start.._at++], Syntax.Json).Text;
        }

        private char SkipSpace()
        {
            while (_at < text.Length && char.IsWhiteSpace(text[_at])) _at++;
            return _at < text.Length ? text[_at] : '\0';
        }
    }

    // ───────────────────────── XML and HTML ─────────────────────────

    private enum Kind { Text, Data, Open, Close, Other }

    /// <param name="Kind">Text, a CDATA section, a tag, or a comment, instruction or document type.</param>
    /// <param name="Start">Where it starts.</param>
    /// <param name="End">Where it ends.</param>
    /// <param name="Name">A tag's name.</param>
    /// <param name="IsEmpty">Whether a tag closes itself.</param>
    private sealed record Token(Kind Kind, int Start, int End, string Name = "", bool IsEmpty = false)
    {
        public List<Attribute> Attributes { get; } = [];
    }

    /// <param name="Start">Where the space before it starts.</param>
    private readonly record struct Attribute(string Name, int Start, int ValueStart, int ValueEnd, int End, bool IsQuoted);

    private sealed class Markup(string text, bool isHtml, Finder terms, Finder values)
    {
        // Without their tags these would show as text, or run.
        private static readonly HashSet<string> WithContent = new(StringComparer.OrdinalIgnoreCase)
            { "script", "style", "title", "textarea", "template", "iframe", "object", "svg", "math" };

        // Their content is code. A cut word in it can be read back.
        private static readonly HashSet<string> Code = new(StringComparer.OrdinalIgnoreCase) { "script", "style" };

        // Attributes people read. Any other holds a code, an address or a list of names.
        private static readonly HashSet<string> Sentences = new(StringComparer.OrdinalIgnoreCase)
            { "alt", "title", "content", "value", "placeholder", "label", "summary", "aria-label", "aria-description" };

        private readonly List<Token> _tokens = [];
        private readonly Dictionary<string, string> _namespaces = new(StringComparer.Ordinal);

        internal List<Edit> Edits()
        {
            Tokenize();
            var ends = isHtml ? null : ClosingTags();
            var edits = new List<Edit>();
            for (var i = 0; i < _tokens.Count; i++)
            {
                var token = _tokens[i];
                switch (token.Kind)
                {
                    // A comment, an instruction or a document type.
                    case Kind.Other when terms(Shown(token.Start, token.End)).Count > 0:
                        edits.Add(new(token.Start, token.End, ""));
                        break;
                    case Kind.Close when isHtml && NameHolds(token.Name):
                        edits.Add(new(token.Start, token.End, ""));
                        break;
                    case Kind.Open when EndOfRemoved(i, ends) is { } last:
                        edits.Add(new(token.Start, _tokens[last].End, ""));
                        i = last;
                        break;
                    case Kind.Open:
                        edits.AddRange(token.Attributes.Select(Scrubbed).OfType<Edit>());
                        break;
                }
            }
            return edits;
        }

        /// <summary>The last token that goes with the tag at <paramref name="i"/>; null when the tag stays.</summary>
        private int? EndOfRemoved(int i, Dictionary<int, int>? ends)
        {
            var token = _tokens[i];
            if (ends == null)
            {
                // HTML shows the content of a tag that is gone, so only the tag goes.
                if (NameHolds(token.Name))
                    return WithContent.Contains(token.Name) ? CloseOf(i) : i;
                return Code.Contains(token.Name) && CloseOf(i) is var close && close > i
                    && terms(text[token.End.._tokens[close].Start]).Count > 0 ? close : null;
            }

            var end = ends[i];
            if (NameHolds(token.Name)) return end;
            return end == i + 2 && _tokens[i + 1].Kind is (Kind.Text or Kind.Data) && ShowsTerm(TextOf(_tokens[i + 1]), terms, values)
                ? end : null;
        }

        private string TextOf(Token token) => token.Kind == Kind.Data
            ? text[(token.Start + "<![CDATA[".Length)..(token.End - "]]>".Length)]
            : Shown(token.Start, token.End);

        /// <summary>The closing tag of an HTML element, or the tag itself when there is none.</summary>
        private int CloseOf(int open)
        {
            var name = _tokens[open].Name;
            if (_tokens[open].IsEmpty) return open;
            var depth = 0;
            for (var i = open; i < _tokens.Count; i++)
            {
                if (!string.Equals(_tokens[i].Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                if (_tokens[i].Kind == Kind.Open && !_tokens[i].IsEmpty) depth++;
                else if (_tokens[i].Kind == Kind.Close && --depth == 0) return i;
            }
            return open;
        }

        private Dictionary<int, int> ClosingTags()
        {
            var ends = new Dictionary<int, int>();
            var open = new Stack<int>();
            for (var i = 0; i < _tokens.Count; i++)
            {
                if (_tokens[i].Kind == Kind.Open)
                {
                    ends[i] = i;
                    if (!_tokens[i].IsEmpty) open.Push(i);
                }
                else if (_tokens[i].Kind == Kind.Close && open.Count > 0)
                    ends[open.Pop()] = i;
            }
            return ends;
        }

        private Edit? Scrubbed(Attribute attribute)
        {
            if (NameHolds(attribute.Name)) return new(attribute.Start, attribute.End, "");
            var value = Shown(attribute.ValueStart, attribute.ValueEnd);
            if (!isHtml && (attribute.Name == "xmlns" || attribute.Name.StartsWith("xmlns:", StringComparison.Ordinal)))
            {
                if (terms(value).Count == 0) return null;
                // The prefix has to keep a meaning, or the file can't be read.
                if (!_namespaces.TryGetValue(value, out var neutral))
                    _namespaces[value] = neutral = $"urn:x:{_namespaces.Count + 1}";
                return new(attribute.ValueStart, attribute.ValueEnd, neutral);
            }

            var goes = attribute.IsQuoted
                ? ShowsTerm(value, terms, values, isCode: isHtml && !Sentences.Contains(attribute.Name))
                : terms(value).Count > 0 || values(value).Count > 0;
            return goes ? new(attribute.Start, attribute.End, "") : null;
        }

        private bool NameHolds(string name) =>
            terms(name).Count > 0 || (name.Contains(':') && name.Split(':').Any(part => terms(part).Count > 0));

        private string Shown(int start, int end) => Read(text[start..end], Syntax.Markup).Text;

        private void Tokenize()
        {
            var at = 0;
            while (at < text.Length)
            {
                var tag = text.IndexOf('<', at);
                var token = tag < 0 ? null : TagAt(tag);
                // A "<" that starts nothing is text.
                while (tag >= 0 && token == null)
                {
                    tag = text.IndexOf('<', tag + 1);
                    token = tag < 0 ? null : TagAt(tag);
                }
                var textEnd = token?.Start ?? text.Length;
                if (textEnd > at) _tokens.Add(new(Kind.Text, at, textEnd));
                if (token == null) return;
                _tokens.Add(token);
                at = token.End;

                // The content of a script has no tags, whatever it looks like.
                if (isHtml && token is { Kind: Kind.Open, IsEmpty: false } && Code.Contains(token.Name))
                {
                    var close = text.IndexOf("</" + token.Name, at, StringComparison.OrdinalIgnoreCase);
                    if (close < 0) close = text.Length;
                    if (close > at) _tokens.Add(new(Kind.Text, at, close));
                    at = close;
                }
            }
        }

        private Token? TagAt(int start)
        {
            var rest = text.AsSpan(start);
            if (rest.StartsWith("<!--")) return Until("-->", Kind.Other);
            if (rest.StartsWith("<![CDATA[")) return Until("]]>", Kind.Data);
            if (rest.StartsWith("<?")) return Until("?>", Kind.Other);
            if (rest.StartsWith("<!")) return DocumentType(start);
            var isClosing = rest.StartsWith("</");
            var at = start + (isClosing ? 2 : 1);
            if (at >= text.Length || !(char.IsLetter(text[at]) || text[at] is '_' or ':')) return null;

            var nameStart = at;
            while (at < text.Length && !IsNameEnd(text[at])) at++;
            var name = text[nameStart..at];
            var attributes = new List<Attribute>();
            var isEmpty = false;
            while (true)
            {
                var gap = at;
                while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] == '/'))
                {
                    isEmpty = text[at] == '/';
                    at++;
                }
                if (at >= text.Length) return null;
                if (text[at] == '>') break;
                isEmpty = false;

                // The slash of <br/> isn't part of an attribute, and a stray "=" starts one in HTML.
                var attributeName = at++;
                while (at < text.Length && !IsNameEnd(text[at]) && text[at] != '=') at++;
                var attributeEnd = at;
                var equals = at;
                while (equals < text.Length && char.IsWhiteSpace(text[equals])) equals++;
                if (equals >= text.Length || text[equals] != '=')
                {
                    attributes.Add(new(text[attributeName..attributeEnd], gap, attributeEnd, attributeEnd, attributeEnd, true));
                    continue;
                }
                at = equals + 1;
                while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
                if (at >= text.Length) return null;
                if (text[at] is '"' or '\'')
                {
                    var close = text.IndexOf(text[at], at + 1);
                    if (close < 0) return null;
                    attributes.Add(new(text[attributeName..attributeEnd], gap, at + 1, close, close + 1, true));
                    at = close + 1;
                }
                else
                {
                    var valueStart = at;
                    while (at < text.Length && text[at] != '>' && !char.IsWhiteSpace(text[at])) at++;
                    attributes.Add(new(text[attributeName..attributeEnd], gap, valueStart, at, at, false));
                }
            }

            var token = new Token(isClosing ? Kind.Close : Kind.Open, start, at + 1, name, isEmpty && !isClosing);
            token.Attributes.AddRange(attributes);
            return token;

            Token? Until(string end, Kind kind) =>
                text.IndexOf(end, start, StringComparison.Ordinal) is var close and >= 0 ? new(kind, start, close + end.Length) : null;
        }

        /// <summary>A document type, with the declarations it may hold in square brackets.</summary>
        private Token? DocumentType(int start)
        {
            var depth = 0;
            for (var at = start; at < text.Length; at++)
            {
                if (text[at] is '"' or '\'')
                {
                    at = text.IndexOf(text[at], at + 1);
                    if (at < 0) return null;
                }
                else if (text[at] == '[') depth++;
                else if (text[at] == ']') depth--;
                else if (text[at] == '>' && depth <= 0) return new(Kind.Other, start, at + 1);
            }
            return null;
        }

        private static bool IsNameEnd(char c) => char.IsWhiteSpace(c) || c is '/' or '>';
    }
}
