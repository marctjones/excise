namespace Excise.Copy.Tests;

/// <summary>
/// Scores a copied payload against the source document. Each dimension is its own
/// number (#2767). Plain text is not scored for bold, links or list styles.
/// </summary>
internal static class CopyScorer
{
    public static CopyScore Score(CopyFormat format, string payload, CopiedDocument source)
    {
        var copy = CopyReaders.Read(format, payload);
        var (missing, added, changed, words) = ScoreWords(source.Words, copy.Words);
        return new CopyScore
        {
            Format = format,
            Words = words,
            WordsMissing = missing,
            WordsAdded = added,
            WordsChanged = changed,
            ReadingOrder = ScoreOrder(source.Words, copy.Words),
            Paragraphs = ScoreParagraphs(source.Paragraphs, copy.Paragraphs),
            Lists = format == CopyFormat.Plain ? null : ScoreLists(source.Lists, copy.Lists),
            Tables = ScoreTables(source.Cells, copy.Cells),
            BoldItalic = format == CopyFormat.Plain ? null : ScoreStyle(source.Words, copy.Words),
            Links = format == CopyFormat.Plain ? null : ScoreLinks(source.Links, copy.Links),
        };
    }

    public static CopyScore ScoreAgainst(CopyFormat format, string payload, CopyFormat sourceFormat, string source) =>
        Score(format, payload, CopyReaders.Read(sourceFormat, source));

    private static (int Missing, int Added, int Changed, double Score) ScoreWords(
        List<CopiedWord> source, List<CopiedWord> copy)
    {
        var src = CountWords(source);
        var dst = CountWords(copy);
        var missing = 0;
        var added = 0;
        foreach (var word in src.Keys.Union(dst.Keys, StringComparer.Ordinal))
        {
            src.TryGetValue(word, out var s);
            dst.TryGetValue(word, out var c);
            if (s > c) missing += s - c;
            if (c > s) added += c - s;
        }
        // A substitution shows up as one missing and one added; count that pair as changed.
        var changed = Math.Min(missing, added);
        missing -= changed;
        added -= changed;
        var denom = Math.Max(source.Count, 1);
        var score = source.Count == 0 && copy.Count == 0 ? 1
            : source.Count == 0 ? 0
            : Math.Max(0, 1.0 - (missing + added + changed) / (double)denom);
        return (missing, added, changed, score);
    }

    private static double ScoreOrder(List<CopiedWord> source, List<CopiedWord> copy)
    {
        var a = source.Select(w => w.Text).ToList();
        var b = copy.Select(w => w.Text).ToList();
        if (a.Count < 2) return 1;
        var positions = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
        for (var i = 0; i < b.Count; i++)
        {
            if (!positions.TryGetValue(b[i], out var q))
                positions[b[i]] = q = new Queue<int>();
            q.Enqueue(i);
        }
        var mapped = new List<int>();
        foreach (var word in a)
        {
            if (positions.TryGetValue(word, out var q) && q.Count > 0)
                mapped.Add(q.Dequeue());
        }
        if (mapped.Count < 2) return mapped.Count == a.Count ? 1 : 0;
        var kept = 0;
        var pairs = 0;
        for (var i = 0; i < mapped.Count; i++)
        {
            for (var j = i + 1; j < mapped.Count; j++)
            {
                pairs++;
                if (mapped[i] < mapped[j]) kept++;
            }
        }
        return pairs == 0 ? 1 : kept / (double)pairs;
    }

    private static double ScoreParagraphs(List<string> source, List<string> copy)
    {
        if (source.Count == 0 && copy.Count == 0) return 1;
        if (source.Count == 0) return 0;
        // Joined or split changes the paragraph count. A missing word inside a
        // paragraph is a words fault, not a paragraph fault.
        var faults = Math.Abs(source.Count - copy.Count);
        return Math.Max(0, 1.0 - faults / (double)source.Count);
    }

    private static double ScoreLists(List<CopiedListItem> source, List<CopiedListItem> copy)
    {
        if (source.Count == 0 && copy.Count == 0) return 1;
        if (source.Count == 0) return copy.Count == 0 ? 1 : 0;
        var n = Math.Min(source.Count, copy.Count);
        var ok = 0;
        for (var i = 0; i < n; i++)
        {
            if (source[i].Level == copy[i].Level
                && string.Equals(source[i].Marker, copy[i].Marker, StringComparison.Ordinal))
                ok++;
        }
        var faults = source.Count - ok + Math.Max(0, copy.Count - source.Count);
        return Math.Max(0, 1.0 - faults / (double)source.Count);
    }

    private static double ScoreTables(List<CopiedCell> source, List<CopiedCell> copy)
    {
        if (source.Count == 0 && copy.Count == 0) return 1;
        if (source.Count == 0) return 1;
        var ok = 0;
        foreach (var cell in source)
        {
            if (copy.Any(c => c.Row == cell.Row && c.Column == cell.Column
                              && string.Equals(c.Text, cell.Text, StringComparison.Ordinal)))
                ok++;
        }
        return ok / (double)source.Count;
    }

    private static double ScoreStyle(List<CopiedWord> source, List<CopiedWord> copy)
    {
        if (source.Count == 0) return 1;
        var n = Math.Min(source.Count, copy.Count);
        if (n == 0) return 0;
        var ok = 0;
        // Align by LCS positions so a missing word does not shift every style.
        var pairs = Align(source.Select(w => w.Text).ToList(), copy.Select(w => w.Text).ToList());
        foreach (var (i, j) in pairs)
        {
            if (source[i].Bold == copy[j].Bold && source[i].Italic == copy[j].Italic)
                ok++;
        }
        var styled = source.Count(w => w.Bold || w.Italic);
        if (styled == 0)
            return source.Zip(copy).All(p => p.First.Bold == p.Second.Bold && p.First.Italic == p.Second.Italic)
                   || pairs.Count == source.Count && ok == pairs.Count
                ? 1
                : ok / (double)Math.Max(pairs.Count, 1);
        return pairs.Count == 0 ? 0 : ok / (double)pairs.Count;
    }

    private static double ScoreLinks(List<CopiedLink> source, List<CopiedLink> copy)
    {
        if (source.Count == 0 && copy.Count == 0) return 1;
        if (source.Count == 0) return 1;
        var ok = source.Count(link => copy.Any(c =>
            string.Equals(c.Href, link.Href, StringComparison.Ordinal)
            && string.Equals(c.Text, link.Text, StringComparison.Ordinal)));
        return ok / (double)source.Count;
    }

    private static Dictionary<string, int> CountWords(List<CopiedWord> words)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var word in words)
        {
            counts.TryGetValue(word.Text, out var n);
            counts[word.Text] = n + 1;
        }
        return counts;
    }

    private static List<(int I, int J)> Align(List<string> a, List<string> b)
    {
        var dp = new int[a.Count + 1, b.Count + 1];
        for (var i = 1; i <= a.Count; i++)
        {
            for (var j = 1; j <= b.Count; j++)
            {
                dp[i, j] = a[i - 1] == b[j - 1]
                    ? dp[i - 1, j - 1] + 1
                    : Math.Max(dp[i - 1, j], dp[i, j - 1]);
            }
        }
        var pairs = new List<(int, int)>();
        var x = a.Count;
        var y = b.Count;
        while (x > 0 && y > 0)
        {
            if (a[x - 1] == b[y - 1])
            {
                pairs.Add((x - 1, y - 1));
                x--;
                y--;
            }
            else if (dp[x - 1, y] >= dp[x, y - 1]) x--;
            else y--;
        }
        pairs.Reverse();
        return pairs;
    }
}
