using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Excise.Core.Document;
using Excise.Objects;

namespace Excise.Unredact;

/// <summary>A word or name that a redaction could have taken out, and where it was found.</summary>
/// <param name="Text">As it was written.</param>
/// <param name="IsName">Written with a capital and nowhere without one, several such words in a row, or a name by its list.</param>
/// <param name="Sources">The files it is in, the first few.</param>
/// <param name="SourceCount">How many files it is in. A downloaded language list counts as none.</param>
/// <param name="Mentions">How often it is in them, or its place in a list that says how common its words are, turned round.</param>
public sealed record CandidateWord(string Text, bool IsName, IReadOnlyList<string> Sources, int SourceCount, double Mentions);

/// <summary>
/// Collects the words and names of files, for <see cref="RedactionFitAnalyzer"/> to test against the gaps of a redaction:
/// the redacted file itself, other PDFs, saved articles as text or HTML, and word lists. Reads only what it is given.
/// </summary>
public sealed class CandidateWords
{
    /// <summary>What a word list starts with that has a kind and a frequency beside each word, as the lists for languages do.</summary>
    public const string ListHeader = "# excise word list";

    /// <summary>The source name of words from the redacted file itself.</summary>
    public const string ThisFile = "this file";

    /// <summary>The source name of words from the list the caller gave.</summary>
    public const string CallersList = "your list";

    /// <summary>Marks the end of a paragraph or cell, over which no name runs. A line end doesn't: names are broken over two lines.</summary>
    private const char Break = '\u2029';

    private const int MostSources = 3;
    private const int LongestName = 4;

    private sealed class Entry
    {
        public readonly List<string> Sources = [];
        public int SourceCount;
        public string? LastSource;
        public double Mentions;
        public bool IsName;

        public Entry Copy()
        {
            var copy = new Entry { SourceCount = SourceCount, LastSource = LastSource, Mentions = Mentions, IsName = IsName };
            copy.Sources.AddRange(Sources);
            return copy;
        }
    }

    /// <summary>Lower-case words that stand inside a name: "Ludwig van Beethoven", "Conceição da Silva".</summary>
    private static readonly HashSet<string> Particles = new(StringComparer.Ordinal)
        { "de", "da", "do", "dos", "das", "del", "della", "der", "den", "di", "du", "la", "le", "van", "von", "zu", "y", "e", "bin", "al", "of" };

    private readonly Dictionary<string, Entry> _words = new(StringComparer.Ordinal);
    private IReadOnlyList<CandidateWord>? _built;

    /// <summary>Every word and name collected so far, those in most files first.</summary>
    public IReadOnlyList<CandidateWord> Words => _built ??= Build();

    /// <summary>The same words, to add more to without changing these.</summary>
    internal CandidateWords Copy()
    {
        var copy = new CandidateWords();
        foreach (var (word, entry) in _words) copy._words[word] = entry.Copy();
        return copy;
    }

    /// <summary>Add the visible text of every page. Returns how many pages could not be read.</summary>
    public int AddPdf(PdfDocument document, string source)
    {
        ArgumentNullException.ThrowIfNull(document);
        var unread = 0;
        for (var number = 1; number <= document.PageCount; number++)
        {
            try { AddText(document.GetPage(number).Text, source); }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { unread++; }
        }
        return unread;
    }

    /// <summary>Add a saved web page: its text, without its scripts, styles and tags.</summary>
    public void AddHtml(string html, string source) => AddText(HtmlText.Of(html, Break), source);

    /// <summary>Add running text: its words, and the names of up to four words in it.</summary>
    public void AddText(string text, string source)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(source);

        // The words since the last thing that ends a name.
        var run = new List<string>();
        var end = 0;
        foreach (var (start, length) in Tokens(text))
        {
            if (!OnlyBlanks(text, end, start)) run.Clear();
            var word = text.Substring(start, length);
            end = start + length;

            if (length > 1) Add(word, source, isName: false);
            var isCapital = char.IsUpper(word[0]);
            if (!isCapital && !(run.Count > 0 && Particles.Contains(word))) { run.Clear(); continue; }

            run.Add(word);
            if (run.Count > LongestName) run.RemoveAt(0);
            if (isCapital)
                for (var first = run.Count - 2; first >= 0; first--)
                    if (char.IsUpper(run[first][0])) Add(string.Join(' ', run.Skip(first)), source, isName: true);

            // An initial keeps its full stop: "J. Smith". After any other word a full stop ends the name.
            if (length == 1 && end < text.Length && text[end] == '.')
            {
                run[^1] = word + ".";
                end++;
            }
        }
    }

    /// <summary>
    /// Add a saved text or word list by what it holds: a word list, which starts with <see cref="ListHeader"/> or has a
    /// word or name on each line, a web page, or running text.
    /// </summary>
    public void AddFileText(string text, string source)
    {
        ArgumentNullException.ThrowIfNull(text);
        var start = text.AsSpan().TrimStart();
        if (start.StartsWith(ListHeader, StringComparison.OrdinalIgnoreCase)) AddList(text.Split('\n'), source);
        else if (start.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) || start.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
                 || start.StartsWith("<?xml", StringComparison.Ordinal))
            AddHtml(text, source);
        else if (IsPlainList(text)) AddList(text.Split('\n'), source);
        else AddText(text, source);
    }

    /// <summary>Whether nearly all lines are a word or name. Read as running text, the names of two lines would join to one.</summary>
    private static bool IsPlainList(string text)
    {
        int lines = 0, entries = 0;
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw.Trim();
            if (line.IsEmpty || line[0] == '#') continue;
            lines++;
            var blanks = 0;
            foreach (var c in line)
                if (char.IsWhiteSpace(c)) blanks++;
            if (blanks < LongestName && line[^1] is not (',' or ';' or ':' or '!' or '?')) entries++;
        }
        return lines > 1 && entries >= lines * 0.95;
    }

    /// <summary>
    /// Add a word list: one word or name on each line, or, after <see cref="ListHeader"/>, the word, its kind (word, first
    /// name, surname) and how common it is, with tabs between them. Lines that start with # are left out.
    /// </summary>
    public void AddList(IEnumerable<string> lines, string source)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var isLanguage = false;
        foreach (var raw in lines)
        {
            if (raw.StartsWith('#'))
            {
                isLanguage |= raw.StartsWith(ListHeader, StringComparison.OrdinalIgnoreCase);
                continue;
            }
            var fields = raw.Split('\t');
            var word = fields[0].Trim();
            if (word.Length == 0) continue;
            if (!isLanguage) { Add(word, source, isName: char.IsUpper(word[0])); continue; }

            var entry = EntryFor(word);
            // What a language has says nothing about this file, so it never outranks a word that a file has.
            if (entry.SourceCount == 0 && entry.Sources.Count < MostSources && !entry.Sources.Contains(source)) entry.Sources.Add(source);
            entry.IsName |= fields.Length > 1 && fields[1].Contains("name", StringComparison.Ordinal);
            if (entry.SourceCount == 0 && fields.Length > 2
                && double.TryParse(fields[2], System.Globalization.CultureInfo.InvariantCulture, out var frequency))
                entry.Mentions = Math.Max(entry.Mentions, frequency);
            _built = null;
        }
    }

    private void Add(string word, string source, bool isName)
    {
        var entry = EntryFor(word);
        if (entry.SourceCount == 0) { entry.Sources.Clear(); entry.Mentions = 0; }
        // Files are added one after the other, so a word's last file tells a new one.
        if (entry.LastSource != source)
        {
            entry.LastSource = source;
            entry.SourceCount++;
            if (source == CallersList) entry.Sources.Insert(0, source);
            else if (entry.Sources.Count < MostSources) entry.Sources.Add(source);
        }
        entry.Mentions++;
        entry.IsName |= isName;
        _built = null;
    }

    private Entry EntryFor(string word)
    {
        if (!_words.TryGetValue(word, out var entry)) _words[word] = entry = new Entry();
        return entry;
    }

    private IReadOnlyList<CandidateWord> Build() =>
        _words.Select(w => new CandidateWord(w.Key, w.Value.IsName || IsOnlyWrittenWithCapital(w.Key),
                w.Value.Sources, w.Value.SourceCount, w.Value.Mentions))
            .OrderByDescending(w => w.SourceCount)
            .ThenByDescending(w => w.IsName)
            .ThenByDescending(w => w.Mentions)
            .ThenBy(w => w.Text, StringComparer.Ordinal)
            .ToList();

    private bool IsOnlyWrittenWithCapital(string word) =>
        char.IsUpper(word[0]) && !word.Contains(' ') && !_words.ContainsKey(word.ToLowerInvariant());

    private static bool OnlyBlanks(string text, int from, int to)
    {
        for (var i = from; i < to; i++)
            if (text[i] == Break || !char.IsWhiteSpace(text[i])) return false;
        return true;
    }

    /// <summary>
    /// Words: letters and digits, with the marks that belong inside one ("O'Brien", "Smith-Jones", "12/03/2021",
    /// "a@b.org") and a currency sign before an amount.
    /// </summary>
    private static IEnumerable<(int Start, int Length)> Tokens(string text)
    {
        for (var i = 0; i < text.Length;)
        {
            var isMoney = char.GetUnicodeCategory(text[i]) == System.Globalization.UnicodeCategory.CurrencySymbol
                          && i + 1 < text.Length && char.IsDigit(text[i + 1]);
            if (!isMoney && !char.IsLetterOrDigit(text[i])) { i++; continue; }
            var start = i++;
            while (i < text.Length && (IsPartOfWord(text[i])
                       || i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1]) && JoinsWord(text, i)))
                i++;
            yield return (start, i - start);
        }
    }

    private static bool IsPartOfWord(char c) =>
        char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark;

    private static bool JoinsWord(string text, int i) => text[i] switch
    {
        '\'' or '\u2019' or '-' or '\u2010' or '\u2011' or '@' or '_' => true,
        '.' or ',' or '/' or ':' => char.IsDigit(text[i - 1]) && char.IsDigit(text[i + 1])
                                    || text[i] == '.' && char.IsLower(text[i - 1]) && char.IsLower(text[i + 1]),
        _ => false,
    };
}
