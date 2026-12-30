using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Excise.Objects.IO;
using Excise.Rendering.Verification;

namespace Excise.RenderTools;

/// <summary>What a save did to one value.</summary>
internal enum SaveChange
{
    /// <summary>The original has it and the saved file does not.</summary>
    Lost,

    /// <summary>Both have it and it is not the same.</summary>
    Changed,

    /// <summary>The saved file has it and the original does not.</summary>
    Added,
}

/// <param name="Path">How a reader gets to the value from the catalog, the trailer or a page.</param>
/// <param name="Detail">What the two files hold there.</param>
internal sealed record SaveDifference(SaveChange Change, string Path, string Detail)
{
    public override string ToString() => $"{Change} {Path}: {Detail}";
}

/// <summary>The changes a way of writing a file is meant to make; everything else is a difference.</summary>
/// <param name="Expected">True for a change that is meant, from its path and kind.</param>
/// <param name="CompareDecoded">Compare what the lossless filters unpack to, for a save that packs streams again.</param>
internal sealed record SaveRules(Func<SaveChange, string, bool>? Expected = null, bool CompareDecoded = false)
{
    public static SaveRules Exact { get; } = new();
}

/// <summary>One PDF as qpdf reads it: every object, and every stream's bytes with encryption removed.</summary>
internal sealed class QpdfObjects : IDisposable
{
    private readonly JsonDocument _json;
    private readonly Dictionary<string, JsonElement> _objects;
    private readonly string _directory;

    private QpdfObjects(JsonDocument json, string directory, bool warnings)
    {
        _json = json;
        // JsonElement looks a name or a position up by walking from the start, which takes minutes in a large file.
        _objects = [];
        foreach (var entry in json.RootElement.GetProperty("qpdf")[1].EnumerateObject())
            _objects[entry.Name] = entry.Value;
        _directory = directory;
        HasWarnings = warnings;
    }

    /// <summary>qpdf found something wrong in the file, and may have repaired it.</summary>
    public bool HasWarnings { get; }

    public JsonElement Trailer => _objects["trailer"].GetProperty("value");

    /// <summary>Throws <see cref="InvalidDataException"/> with qpdf's own message when it cannot read the file.</summary>
    public static QpdfObjects Load(string pdf, string? password, bool decode, int timeoutMs = 120_000)
    {
        var directory = Directory.CreateDirectory(Path.Combine(PrivateTemp.Root, "qpdf-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var run = ReferenceProcess.Run("qpdf",
            [
                "--json=2", "--json-key=qpdf", "--json-stream-data=file", "--json-stream-prefix=" + Path.Combine(directory, "s"),
                // "specialized" unpacks Flate, LZW, ASCII and run-length data, and leaves pictures as they are.
                decode ? "--decode-level=specialized" : "--decode-level=none",
                "--password=" + password, pdf,
            ], timeoutMs);
            // 3: it read the file and has warnings.
            if (run.ExitCode is not (0 or 3))
                throw new InvalidDataException(run.TimedOut ? "qpdf timed out" : "qpdf: " + ReferenceProcess.Trunc(run.Stderr.Trim(), 300));
            return new QpdfObjects(JsonDocument.Parse(run.Stdout, new JsonDocumentOptions { MaxDepth = 1000 }), directory, run.ExitCode == 3);
        }
        catch
        {
            Directory.Delete(directory, recursive: true);
            throw;
        }
    }

    /// <summary>The object a value stands for, and the reference that named it. An undefined object is null (§7.3.10).</summary>
    public (string? Reference, JsonElement? Value, JsonElement? Stream) Resolve(JsonElement? value)
    {
        string? reference = null;
        for (var hops = 0; hops < 32 && value is { } v; hops++)
        {
            if (!IsReference(v))
                return (reference, v.ValueKind == JsonValueKind.Null ? null : v, null);
            reference = v.GetString()!;
            if (!_objects.TryGetValue("obj:" + reference, out var entry))
                return (reference, null, null);
            if (entry.TryGetProperty("stream", out var stream))
                return (reference, stream.GetProperty("dict"), stream);
            value = entry.GetProperty("value");
        }
        return (reference, null, null);
    }

    public JsonElement? Get(JsonElement? dictionary, string key) =>
        Resolve(dictionary).Value is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty(key, out var value) ? value : null;

    public static string? Text(JsonElement? value) => value is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public (long Length, string Hash) DataOf(JsonElement stream)
    {
        using var file = File.OpenRead(stream.GetProperty("datafile").GetString()!);
        return (file.Length, Convert.ToHexString(SHA256.HashData(file)));
    }

    /// <summary>Every page in order: its reference, and its entries with the inherited ones filled in (§7.7.3.4).</summary>
    public List<QpdfPage> Pages()
    {
        var pages = new List<QpdfPage>();
        var above = new HashSet<string>();
        var visits = 0;
        Visit(Get(Get(Trailer, "/Root"), "/Pages"), new Dictionary<string, JsonElement>());
        return pages;

        void Visit(JsonElement? node, Dictionary<string, JsonElement> inherited)
        {
            var (reference, value, _) = Resolve(node);
            if (value is not { ValueKind: JsonValueKind.Object } dictionary || ++visits > 200_000)
                return;
            // A page may be listed twice; only a node inside itself is a mistake.
            if (reference != null && !above.Add(reference))
                return;
            var own = new Dictionary<string, JsonElement>(inherited);
            var kids = Resolve(Get(dictionary, "/Kids")).Value;
            foreach (var entry in dictionary.EnumerateObject())
            {
                if (kids == null || entry.Name is "/Resources" or "/MediaBox" or "/CropBox" or "/Rotate")
                    own[entry.Name] = entry.Value;
            }
            if (kids is { ValueKind: JsonValueKind.Array } children)
            {
                foreach (var kid in children.EnumerateArray())
                    Visit(kid, own);
            }
            else
            {
                pages.Add(new QpdfPage(reference ?? "", own));
            }
            if (reference != null)
                above.Remove(reference);
        }
    }

    private static bool IsReference(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text
            || !text.EndsWith(" R", StringComparison.Ordinal))
            return false;
        // Strings start with "u:" or "b:" and names with "/" or "n:", so only a reference starts with a digit.
        return char.IsAsciiDigit(text[0]);
    }

    public void Dispose()
    {
        _json.Dispose();
        Directory.Delete(_directory, recursive: true);
    }
}

internal sealed record QpdfPage(string Reference, IReadOnlyDictionary<string, JsonElement> Entries);

/// <summary>
/// Compares a PDF with a file saved from it, as qpdf reads both, so that Excise does not check itself.
/// It follows every reference from the catalog and the document information in the two files side by side,
/// and compares each value, and the bytes of each stream, that it reaches. Object numbers may differ.
/// </summary>
internal sealed class SavedFileComparison
{
    private const int MostDifferences = 200;

    private readonly QpdfObjects _before;
    private readonly QpdfObjects _after;
    private readonly SaveRules _rules;
    private readonly List<SaveDifference> _differences = [];
    private readonly Queue<(string Path, JsonElement? Before, JsonElement? After)> _queue = new();
    private readonly HashSet<(string, string)> _compared = [];

    /// <summary>When pages were copied: where each page of the original went. Null when the whole file is compared.</summary>
    private Dictionary<string, string>? _movedPages;

    private SavedFileComparison(QpdfObjects before, QpdfObjects after, SaveRules rules)
    {
        _before = before;
        _after = after;
        _rules = rules;
    }

    /// <summary>Everything the catalog and the document information reach.</summary>
    public static List<SaveDifference> WholeFile(QpdfObjects before, QpdfObjects after, SaveRules rules)
    {
        var comparison = new SavedFileComparison(before, after, rules);
        foreach (var key in new[] { "/Root", "/Info" })
            comparison._queue.Enqueue((key, before.Get(before.Trailer, key), after.Get(after.Trailer, key)));
        return comparison.Run();
    }

    /// <summary>
    /// Everything the copied pages reach. <paramref name="pages"/> pairs a page of the original with the page
    /// it became, both from 0. A link to a page that was not copied is expected to be gone.
    /// </summary>
    public static List<SaveDifference> CopiedPages(
        QpdfObjects before, QpdfObjects after, IReadOnlyList<(int Before, int After)> pages, SaveRules rules)
    {
        var comparison = new SavedFileComparison(before, after, rules);
        List<QpdfPage> beforePages = before.Pages(), afterPages = after.Pages();
        comparison._movedPages = [];
        foreach (var (from, to) in pages)
        {
            if (to < afterPages.Count && from < beforePages.Count)
                comparison._movedPages[beforePages[from].Reference] = afterPages[to].Reference;
        }
        foreach (var (from, to) in pages)
        {
            var path = "page " + (from + 1).ToString(CultureInfo.InvariantCulture);
            if (from >= beforePages.Count)
            {
                comparison.Report(SaveChange.Added, path, "a page qpdf does not find in the original");
                continue;
            }
            if (to >= afterPages.Count)
            {
                comparison.Report(SaveChange.Lost, path, "the page");
                continue;
            }
            comparison.Entries(path, beforePages[from].Entries, afterPages[to].Entries, isPage: true);
        }
        return comparison.Run();
    }

    private List<SaveDifference> Run()
    {
        while (_queue.Count > 0 && _differences.Count < MostDifferences)
        {
            var (path, before, after) = _queue.Dequeue();
            Compare(path, before, after);
        }
        return _differences;
    }

    private void Report(SaveChange change, string path, string detail)
    {
        if (_rules.Expected?.Invoke(change, path) != true)
            _differences.Add(new SaveDifference(change, path, detail));
    }

    private void Compare(string path, JsonElement? before, JsonElement? after)
    {
        var (beforeReference, a, aStream) = _before.Resolve(before);
        var (afterReference, b, bStream) = _after.Resolve(after);

        if (_movedPages != null && beforeReference != null && IsPageTree(a))
        {
            var expected = _movedPages.GetValueOrDefault(beforeReference);
            if (expected != null && afterReference != expected)
                Report(SaveChange.Changed, path, $"named the page now at {expected}, names {afterReference ?? "nothing"}");
            return;
        }

        if (beforeReference != null && afterReference != null && !_compared.Add((beforeReference, afterReference)))
            return;

        if (a == null && b == null)
            return;
        if (b == null)
        {
            Report(SaveChange.Lost, path, Describe(a, aStream) + (afterReference == null ? "" : $"; the saved file names {afterReference}, which is not there"));
            return;
        }
        if (a == null)
        {
            Report(SaveChange.Added, path, Describe(b, bStream));
            return;
        }

        if (aStream != null || bStream != null)
        {
            if (aStream == null || bStream == null)
            {
                Report(aStream != null ? SaveChange.Lost : SaveChange.Changed, path,
                    $"{Describe(a, aStream)} became {Describe(b, bStream)}");
                return;
            }
            var (beforeLength, beforeHash) = _before.DataOf(aStream.Value);
            var (afterLength, afterHash) = _after.DataOf(bStream.Value);
            if (beforeHash != afterHash)
                Report(afterLength == 0 ? SaveChange.Lost : SaveChange.Changed, path + " (data)", $"{beforeLength} bytes became {afterLength} other bytes");
        }

        switch (a.Value.ValueKind, b.Value.ValueKind)
        {
            case (JsonValueKind.Object, JsonValueKind.Object):
                Entries(path, ToEntries(a.Value), ToEntries(b.Value), isPage: false);
                break;
            case (JsonValueKind.Array, JsonValueKind.Array):
                List<JsonElement> beforeItems = a.Value.EnumerateArray().ToList(), afterItems = b.Value.EnumerateArray().ToList();
                for (var i = 0; i < Math.Max(beforeItems.Count, afterItems.Count); i++)
                    _queue.Enqueue(($"{path}[{i}]", i < beforeItems.Count ? beforeItems[i] : null, i < afterItems.Count ? afterItems[i] : null));
                break;
            case (JsonValueKind.Number, JsonValueKind.Number):
                CompareNumbers(path, a.Value, b.Value);
                break;
            default:
                if (a.Value.GetRawText() != b.Value.GetRawText())
                    Report(SaveChange.Changed, path, $"{Describe(a, null)} became {Describe(b, null)}");
                break;
        }
    }

    private void Entries(string path, IReadOnlyDictionary<string, JsonElement> before, IReadOnlyDictionary<string, JsonElement> after, bool isPage)
    {
        foreach (var key in before.Keys.Union(after.Keys))
        {
            // /Length is about the bytes in one file. A copied page has a new parent, and so has its annotation (/P).
            if (key == "/Length" || (isPage && key == "/Parent") || (_movedPages != null && key == "/P" && before.ContainsKey("/Subtype")))
                continue;
            _queue.Enqueue((path + key,
                before.TryGetValue(key, out var a) ? a : null,
                after.TryGetValue(key, out var b) ? b : null));
        }
    }

    private void CompareNumbers(string path, JsonElement before, JsonElement after)
    {
        if (before.GetRawText() == after.GetRawText())
            return;
        double a = before.GetDouble(), b = after.GetDouble(), error = Math.Abs(a - b);
        // Past 15 digits a double cannot tell the two apart.
        if (error <= Math.Abs(a) * 1e-14)
            return;
        Report(SaveChange.Changed, path, $"{before.GetRawText()} became {after.GetRawText()}");
    }

    private static Dictionary<string, JsonElement> ToEntries(JsonElement dictionary)
    {
        var entries = new Dictionary<string, JsonElement>();
        foreach (var entry in dictionary.EnumerateObject())
            entries[entry.Name] = entry.Value;
        return entries;
    }

    private static bool IsPageTree(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Object } dictionary && dictionary.TryGetProperty("/Type", out var type)
        && QpdfObjects.Text(type) is "/Page" or "/Pages";

    private static string Describe(JsonElement? value, JsonElement? stream)
    {
        if (value is not { } v)
            return "nothing";
        var text = v.GetRawText().ReplaceLineEndings("");
        while (text.Contains("  ", StringComparison.Ordinal))
            text = text.Replace("  ", " ", StringComparison.Ordinal);
        return (stream != null ? "stream " : "") + ReferenceProcess.Trunc(text, 160);
    }
}
