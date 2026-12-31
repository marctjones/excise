using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Excise.TestSupport;

/// <summary>
/// Says in which place of a PDF a text was found, with the names of <c>tests/leak-locations.tsv</c>, which
/// <c>bench/redaction-quality</c> uses too. It reads the file's objects itself, because a check of a redaction can't
/// trust Excise's parser. It doesn't draw the page, so all text of a page's content is <c>page.text</c>, hidden or not.
/// </summary>
internal static class LeakPlaces
{
    /// <summary>Every place and its group, in the order of the list.</summary>
    public static IReadOnlyDictionary<string, string> Groups { get; } = ReadList();

    private static Dictionary<string, string> ReadList()
    {
        using var stream = typeof(LeakPlaces).Assembly.GetManifestResourceStream("leak-locations.tsv")!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => line[0] != '#')
            .Select(line => line.Split('\t')).ToDictionary(row => row[0], row => row[1], StringComparer.Ordinal);
    }

    /// <summary>The place of each string, name or stream that <paramref name="holds"/> says yes to, in the file's order.</summary>
    /// <param name="saved">The PDF.</param>
    /// <param name="inflate">Unpacks a stream body, or gives null when it isn't packed.</param>
    /// <param name="holds">Whether a string's value or a stream's data has the text.</param>
    public static IReadOnlyList<string> Find(byte[] saved, Func<byte[], byte[]?> inflate, Func<byte[], bool> holds)
    {
        var objects = new Objects(holds);
        objects.Read(saved, 0, saved.Length, 0);
        // Reading a packed list of objects can bring more objects, but no more streams.
        foreach (var stream in objects.Streams.ToList())
        {
            stream.Data = inflate(saved[stream.Start..stream.End]) ?? saved[stream.Start..stream.End];
            if (stream.Dictionary.Name("Type") == "ObjStm") objects.ReadPacked(stream.Data, stream.Dictionary);
        }

        var places = new List<string>();
        foreach (var hit in objects.Hits) places.Add(objects.PlaceOf(hit));
        foreach (var stream in objects.Streams.Where(s => s.Dictionary.Name("Type") is not ("ObjStm" or "XRef")))
            places.AddRange(objects.PlacesIn(stream));
        foreach (var place in places)
            if (!Groups.ContainsKey(place)) throw new InvalidOperationException($"{place} is not in tests/leak-locations.tsv");
        return places;
    }

    /// <summary>A dictionary or array, with the key of the one around it that it stands under.</summary>
    private sealed class Frame(Frame? outer, string key, int number, int start)
    {
        public Frame? Outer { get; } = outer;
        public string Key { get; } = key;
        public int Number { get; } = number;
        public int Start { get; } = start;
        public bool IsArray { get; init; }
        public string Current { get; set; } = "";
        public Dictionary<string, string> Names { get; } = new(StringComparer.Ordinal);

        /// <summary>The value of a key when it is a name, empty when it is something else, null when there is no such key.</summary>
        public string? Name(string key) => Names.GetValueOrDefault(key);
        public bool Has(params string[] keys) => keys.Any(Names.ContainsKey);
    }

    /// <summary>A string or name with the text, or a reference to an object: the dictionary it is in and its key there.</summary>
    private readonly record struct Spot(Frame? Frame, string Key, int Number, int Start);

    private sealed class Body(Frame dictionary, int start, int end)
    {
        public Frame Dictionary { get; } = dictionary;
        public int Start { get; } = start;
        public int End { get; } = end;
        public byte[] Data { get; set; } = [];
    }

    private sealed class Objects(Func<byte[], bool> holds)
    {
        public List<Spot> Hits { get; } = [];
        public List<Body> Streams { get; } = [];
        private readonly Dictionary<int, Spot> _users = [];
        private readonly Dictionary<int, int> _newest = [];
        private int _info;

        public void ReadPacked(byte[] data, Frame dictionary)
        {
            // The head lists each object's number and offset; without /First, the first bracket ends it.
            var head = Encoding.Latin1.GetString(data);
            head = head[..(head.IndexOfAny(['<', '[', '(', '/']) is var end and >= 0 ? end : head.Length)];
            var numbers = head.Split((char[])[' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)
                .TakeWhile(part => int.TryParse(part, out _)).Select(int.Parse).ToArray();
            for (var i = 0; i + 1 < numbers.Length; i += 2)
            {
                var from = head.Length + numbers[i + 1] - numbers[1];
                var to = i + 3 < numbers.Length ? head.Length + numbers[i + 3] - numbers[1] : data.Length;
                if (from < 0 || to > data.Length || from >= to) continue;
                _newest[numbers[i]] = Math.Max(_newest.GetValueOrDefault(numbers[i], -1), dictionary.Start);
                Read(data, from, to, numbers[i], dictionary.Start);
            }
        }

        /// <summary>Goes through the tokens (§7.2) of a file or of one packed object.</summary>
        public void Read(byte[] data, int from, int to, int number, int start = 0)
        {
            Frame? frame = null, closed = null;
            var numbers = new List<int>();
            for (var i = from; i < to;)
            {
                var c = (char)data[i];
                if (c == '%')
                {
                    while (i < to && data[i] is not ((byte)'\r' or (byte)'\n')) i++;
                }
                else if (c == '(' || (c == '<' && !(i + 1 < to && data[i + 1] == '<')))
                {
                    var value = SavedPdfLeakScanner.ReadString(data, i, to, out i);
                    if (value != null && holds(value)) Hits.Add(new Spot(frame, frame?.Current ?? "", number, start));
                    HasValue(frame);
                    numbers.Clear();
                }
                else if (c == '[' || (c == '<' && data[i + 1] == '<'))
                {
                    frame = new Frame(frame, frame?.Current ?? "", number, start) { IsArray = c == '[', Current = c == '[' ? frame?.Current ?? "" : "" };
                    i += c == '[' ? 1 : 2;
                    numbers.Clear();
                }
                else if (c == ']' || (c == '>' && i + 1 < to && data[i + 1] == '>'))
                {
                    (closed, frame) = (frame, frame?.Outer);
                    i += c == ']' ? 1 : 2;
                    numbers.Clear();
                    HasValue(frame);
                }
                else if (c == '/')
                {
                    var first = ++i;
                    while (i < to && SavedPdfLeakScanner.IsRegularCharacter(data[i])) i++;
                    var name = Encoding.Latin1.GetString(data, first, i - first);
                    if (frame is { IsArray: false })
                    {
                        // A name after a key that has no value yet is the value.
                        if (frame.Current.Length > 0 && frame.Names[frame.Current] == Open) frame.Names[frame.Current] = name;
                        else { frame.Current = name; frame.Names[name] = Open; }
                    }
                    if (holds(data[first..i])) Hits.Add(new Spot(frame, frame?.Current ?? "", number, start));
                    numbers.Clear();
                }
                else if (SavedPdfLeakScanner.IsRegularCharacter(data[i]))
                {
                    var first = i;
                    while (i < to && SavedPdfLeakScanner.IsRegularCharacter(data[i])) i++;
                    var word = Encoding.Latin1.GetString(data, first, i - first);
                    HasValue(frame);
                    if (int.TryParse(word, out var value))
                    {
                        numbers.Add(value);
                        continue;
                    }
                    if (word == "obj" && numbers.Count > 1)
                    {
                        (number, start, frame) = (numbers[^2], first, null);
                        _newest[number] = start;
                    }
                    else if (word == "endobj") number = 0;
                    else if (word == "R" && numbers.Count > 1)
                    {
                        if (frame is { Outer: null, Current: "Info" } && frame.Has("Root")) _info = numbers[^2];
                        // The way down from the page or the document says what an object is for, not the way back up.
                        if (frame?.Current is not ("Parent" or "P" or "Pg" or "Prev" or "Popup" or "IRT"))
                            _users.TryAdd(numbers[^2], new Spot(frame, frame?.Current ?? "", number, start));
                    }
                    else if (word.StartsWith("stream", StringComparison.Ordinal) && frame == null && closed != null)
                    {
                        var body = SavedPdfLeakScanner.BodyStart(data, first + "stream".Length, to);
                        var length = data.AsSpan(body, to - body).IndexOf("endstream"u8);
                        var end = length < 0 ? to : body + length;
                        Streams.Add(new Body(closed, body, end));
                        i = length < 0 ? to : end + "endstream".Length;
                    }
                    numbers.Clear();
                }
                else i++;
            }
        }

        private const string Open = "?"; // a key whose value has not been read

        private static void HasValue(Frame? frame)
        {
            if (frame is { IsArray: false, Current.Length: > 0 } && frame.Names[frame.Current] == Open) frame.Names[frame.Current] = "";
        }

        public IEnumerable<string> PlacesIn(Body stream)
        {
            var dictionary = stream.Dictionary;
            if (dictionary.Has("Length1", "Length2", "Length3")) yield break;
            if (IsOld(dictionary.Number, dictionary.Start))
            {
                if (holds(stream.Data) || Texts(stream.Data).Any()) yield return "structure.earlier-version";
                yield break;
            }
            if (dictionary.Name("Subtype") == "Image")
            {
                if (holds(stream.Data)) yield return "properties.picture-metadata";
                yield break;
            }
            var place = dictionary.Name("Type") switch
            {
                "Metadata" => "properties.metadata",
                "EmbeddedFile" => "hidden.attachment",
                _ => PlaceOfObject(dictionary.Number, 0) ?? "structure.unused-object",
            };
            if (place is "page.text" or "comment.look" or "form.look" or "structure.unused-object")
            {
                foreach (var text in Texts(stream.Data)) yield return text ?? place;
            }
            else if (holds(stream.Data)) yield return place;
        }

        /// <summary>The strings in page content that have the text: a tag's place, or null for text that is drawn.</summary>
        private IEnumerable<string?> Texts(byte[] content)
        {
            var inner = new Objects(holds);
            inner.Read(content, 0, content.Length, 0);
            foreach (var hit in inner.Hits) yield return Direct(hit) is { } tag && tag.StartsWith("structure.", StringComparison.Ordinal) ? tag : null;
            if (inner.Hits.Count == 0 && SavedPdfLeakScanner.ShownText(content).Any(holds)) yield return null;
        }

        private bool IsOld(int number, int start) => _newest.TryGetValue(number, out var newest) && start < newest;

        public string PlaceOf(Spot spot)
        {
            if (IsOld(spot.Number, spot.Start)) return "structure.earlier-version";
            if (spot.Number > 0 && spot.Number != _info && !_users.ContainsKey(spot.Number)) return "structure.unused-object";
            return Direct(spot) ?? PlaceOfObject(spot.Number, 0) ?? "structure.other";
        }

        /// <summary>What an object is for, from who refers to it. Null when nobody does.</summary>
        private string? PlaceOfObject(int number, int depth)
        {
            if (number == _info && number > 0) return "properties.info";
            if (depth > 12 || !_users.TryGetValue(number, out var user)) return null;
            return Direct(user) ?? PlaceOfObject(user.Number, depth + 1) ?? "structure.other";
        }

        /// <summary>The place as far as the object itself shows it, from the innermost dictionary outwards.</summary>
        private static string? Direct(Spot spot)
        {
            var key = spot.Key;
            for (var frame = spot.Frame; frame != null; key = frame.Key, frame = frame.Outer)
                if (!frame.IsArray && Named(frame, key) is { } place) return place;
            return null;
        }

        private static string? Named(Frame d, string key)
        {
            var (type, subtype, action) = (d.Name("Type"), d.Name("Subtype"), d.Name("S"));
            var isSignature = type == "Sig" || d.Has("ByteRange");
            var isField = d.Has("FT") || subtype == "Widget" || (d.Has("T", "TU") && d.Has("Kids", "V", "DV") && action == null);
            var isComment = type == "Annot" || (subtype != null && d.Has("Rect"));
            var isTag = type == "StructElem" || (action != null && d.Has("K", "Pg", "Alt", "ActualText"));
            return key switch
            {
                "JS" or "JavaScript" => "structure.script",
                "URI" => "link.address",
                "XFA" => "form.xfa",
                "Metadata" => "properties.metadata",
                "PieceInfo" => "structure.private-data",
                "PageLabels" => "properties.page-label",
                "OCProperties" => "properties.layer-name",
                "EmbeddedFiles" or "AF" or "EF" or "FS" => "hidden.attachment",
                "DSS" => "form.signature",
                "Dest" or "Dests" => "structure.destination",
                _ when isSignature => "form.signature",
                "ActualText" or "Alt" => "structure.tag",
                "E" or "T" when isTag => "structure.tag",
                "F" or "UF" or "Win" when action is "Launch" or "GoToR" or "SubmitForm" or "ImportData" => "link.address",
                "F" or "UF" or "Desc" when type is "Filespec" or "F" || d.Has("EF") => "hidden.attachment",
                "D" when action is "GoTo" or "GoToR" => "structure.destination",
                "AP" => isField ? "form.look" : "comment.look",
                "V" or "DV" or "RV" or "Opt" when isField => "form.value",
                "T" or "TU" or "TM" or "MK" when isField => "form.label",
                "T" when isComment => "comment.author",
                "Contents" when type == "Page" || d.Has("MediaBox") => "page.text",
                "Contents" or "RC" or "Subj" or "OverlayText" when isComment => "comment.text",
                "Title" when d.Has("Parent") => "properties.bookmark",
                "Name" when type == "OCG" => "properties.layer-name",
                "P" when d.Has("St") || action is "D" or "R" or "r" or "A" or "a" => "properties.page-label",
                "XObject" => "page.text",
                _ => null,
            };
        }
    }
}
