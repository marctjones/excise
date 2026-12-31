using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Excise.Content;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fonts;

/// <summary>
/// #1920: which character codes every font in a document still draws, read
/// through the one content-stream walk with a usage sink. The redaction that
/// removes a term compares a snapshot taken before it with one taken after,
/// and only codes no stream draws any more may leave the font programs and
/// their /ToUnicode, /W and /Widths.
/// </summary>
/// <remarks>
/// <para><b>Errs toward "still drawn".</b> A code counted that is not really
/// drawn keeps its glyph (the leak #1920 is about, for that one code); a code
/// missed that IS drawn would blank a glyph a reader paints, which changes the
/// page. So every stream that may paint is walked whatever its visibility:
/// page content, form XObjects (through <c>Do</c>), tiling patterns, soft-mask
/// groups, Type3 glyph procedures, every appearance stream of every annotation
/// (all of <c>/N</c>, <c>/R</c>, <c>/D</c> and their states, hidden or not) and
/// of every AcroForm widget, whether a page lists it or not. A form field's
/// value is text a viewer regenerating the appearance draws with the font its
/// <c>/DA</c> names, so its characters are recorded too
/// (<see cref="FieldText"/>). A stream that cannot be decoded or walked marks
/// every font its resources could name as <see cref="Uncertain"/>: those are
/// never edited.</para>
/// <para>Fonts are keyed by object number (an eviction re-parses a font into a
/// new instance; the number survives), or by the dictionary itself when it is a
/// direct object.</para>
/// </remarks>
internal sealed class FontGlyphUsage
{
    /// <summary>What one font draws.</summary>
    internal sealed class FontUse(PdfDictionary font)
    {
        /// <summary>The font dictionary, as last seen.</summary>
        public PdfDictionary Font { get; set; } = font;

        /// <summary>Character codes shown with this font.</summary>
        public HashSet<int> Codes { get; } = new();

        /// <summary>CIDs those codes selected (the code itself for a simple font).</summary>
        public HashSet<int> Cids { get; } = new();

        /// <summary>The walker's Unicode for each code shown.</summary>
        public Dictionary<int, string> Unicode { get; } = new();

        /// <summary>The CID each code shown selected.</summary>
        public Dictionary<int, int> CodeToCid { get; } = new();

        /// <summary>How many characters are shown with this font.</summary>
        public int Shown { get; set; }
    }

    /// <summary>
    /// Where a document shows text, for writing its codes again: for each page or stream, the font of each operator that
    /// shows text, by the offset at which the operator ends.
    /// </summary>
    internal sealed class TextShows
    {
        /// <summary>By <see cref="PdfPage"/> or <see cref="PdfStream"/>.</summary>
        public Dictionary<object, Dictionary<int, object>> Places { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Fonts whose codes can't be changed: a stream takes its font from more than one place, or a word space
        /// hangs on the code 32.</summary>
        public HashSet<object> Fixed { get; } = [];
    }

    private const int MaxFormDepth = 64;

    private readonly FormRunBudget _formRuns = new();

    private readonly PdfDocument _document;
    private readonly CancellationToken _cancellationToken;
    private readonly HashSet<PdfStream> _formPath = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PdfStream> _nestedSeen = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PdfDictionary> _type3Seen = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PdfStream> _appearancesSeen = new(ReferenceEqualityComparer.Instance);
    private readonly List<(PdfStream Stream, PdfDictionary? Scope, PdfDictionary? Extra)> _nested = new();
    private PdfPage? _page;
    private readonly TextShows? _shows;

    /// <summary>The page or stream being walked, and whether its font names always mean the same fonts.</summary>
    private (object Place, bool OwnFonts) _walking;

    /// <summary>Usage by font key (object number, or the direct dictionary).</summary>
    public Dictionary<object, FontUse> Fonts { get; } = new();

    /// <summary>Fonts some unreadable stream could have drawn with.</summary>
    public HashSet<object> Uncertain { get; } = new();

    /// <summary>
    /// Code points of form-field values (and FreeText contents) whose default
    /// appearance names the font: a viewer that regenerates the appearance
    /// draws them with it.
    /// </summary>
    public Dictionary<object, HashSet<int>> FieldText { get; } = new();

    private FontGlyphUsage(PdfDocument document, TextShows? shows, CancellationToken cancellationToken)
    {
        _document = document;
        _shows = shows;
        _cancellationToken = cancellationToken;
    }

    /// <summary>
    /// The key for <paramref name="font"/>, reached as <paramref name="raw"/> in
    /// a resource dictionary: the object number of the reference when it is one
    /// (an object in an object stream carries no number of its own), else the
    /// dictionary instance itself.
    /// </summary>
    internal static object KeyOf(PdfDictionary font, PdfObject? raw) =>
        font.ObjectNumber is { } n ? n : raw is PdfReference r ? r.ObjectNum : font;

    private readonly Dictionary<PdfDictionary, object> _keys = new(ReferenceEqualityComparer.Instance);

    private object KeyFor(PdfDictionary font, ContentStreamWalker walker, string name)
    {
        if (_keys.TryGetValue(font, out var key)) return key;
        PdfObject? raw = null;
        foreach (var resources in walker.ActiveResources.Append(_page?.Resources))
        {
            if (resources == null) continue;
            if (resources.ResolveDictionary(_document, "Font") is not { } fonts) continue;
            if (fonts.GetOptional(name) is { } entry && ReferenceEquals(_document.Resolve(entry), font)) { raw = entry; break; }
        }
        return _keys[font] = KeyOf(font, raw);
    }

    /// <summary>Walk the whole document.</summary>
    public static FontGlyphUsage Collect(PdfDocument document, CancellationToken cancellationToken = default)
    {
        var usage = new FontGlyphUsage(document, null, cancellationToken);
        usage.Run();
        return usage;
    }

    /// <summary>As <see cref="Collect"/>, and note where the text is.</summary>
    public static FontGlyphUsage CollectWithPlaces(PdfDocument document, out TextShows shows)
    {
        var usage = new FontGlyphUsage(document, shows = new TextShows(), CancellationToken.None);
        usage.Run();
        return usage;
    }

    private void Run()
    {
        var acroForm = _document.Catalog.ResolveDictionary(_document, "AcroForm");
        var defaultResources = acroForm == null ? null
            : acroForm.ResolveDictionary(_document, "DR");

        for (var pageNumber = 1; pageNumber <= _document.PageCount; pageNumber++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var page = _document.GetPage(pageNumber);
            _page = page;
            WalkPage(page);

            if (page.Dictionary.ResolveArray(_document, "Annots") is { } annots)
                foreach (var item in annots)
                    if (_document.Resolve(item) is PdfDictionary annot)
                        WalkAnnotation(annot, defaultResources);
            DrainNested();
        }

        // Widgets no page lists still hold appearances a viewer may show.
        var fonts = new Dictionary<PdfDictionary, PdfObject?>(ReferenceEqualityComparer.Instance);
        foreach (var (field, _, parent) in FieldTree.Walk(_document))
        {
            var da = field.GetOptional("DA") ?? (parent != null ? fonts[parent] : null) ?? acroForm?.GetOptional("DA");
            fonts[field] = da;
            WalkField(field, da, defaultResources);
        }
    }

    private void WalkPage(PdfPage page)
    {
        var resources = page.Resources;
        byte[] content;
        try
        {
            if (!page.TryGetContentStreamBytes(out content, out _))
                MarkUncertain(resources);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            MarkUncertain(resources);
            return;
        }

        _walking = (page, true);
        var walker = new ContentStreamWalker(content, page);
        if (resources != null) walker.PushResources(resources);
        var sink = new UsageSink(this, walker);
        try
        {
            walker.Walk(ref sink, _cancellationToken);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            MarkUncertain(resources);
        }
    }

    private void WalkAnnotation(PdfDictionary annot, PdfDictionary? defaultResources)
    {
        foreach (var appearance in AnnotationAppearances.All(_document, annot))
            WalkAppearance(appearance.Stream, defaultResources);

        // A FreeText annotation's /Contents is regenerated with its /DA font.
        if (annot.ResolveName(_document, "Subtype") == "FreeText")
            RecordFieldText(annot.GetOptional("DA"), defaultResources, null, annot.GetOptional("Contents"));
    }

    private void WalkAppearance(PdfStream stream, PdfDictionary? defaultResources)
    {
        if (!_appearancesSeen.Add(stream)) return;
        var page = _page ?? (_document.PageCount > 0 ? _document.GetPage(1) : null);
        if (page == null) return;
        var walker = new ContentStreamWalker(Array.Empty<byte>(), page);
        // §12.7.3.3: an appearance's names fall back to the form's /DR.
        if (defaultResources != null) walker.PushResources(defaultResources);
        RunForm(walker, stream, fromIdentityCtm: true);
        DrainNested();
    }

    private void WalkField(PdfDictionary field, PdfObject? da, PdfDictionary? defaultResources)
    {
        var fieldResources = field.ResolveDictionary(_document, "DR")
            ?? defaultResources;

        WalkAnnotationAppearanceOnly(field, defaultResources);

        RecordFieldText(da, defaultResources, fieldResources, field.GetOptional("V"));
        RecordFieldText(da, defaultResources, fieldResources, field.GetOptional("DV"));
        RecordFieldText(da, defaultResources, fieldResources, field.GetOptional("Opt"));
        if (field.ResolveDictionary(_document, "MK") is { } mk)
            foreach (var key in new[] { "CA", "RC", "AC" })
                RecordFieldText(da, defaultResources, fieldResources, mk.GetOptional(key));
    }

    private void WalkAnnotationAppearanceOnly(PdfDictionary widget, PdfDictionary? defaultResources)
    {
        if (widget.ResolveDictionary(_document, "AP") is null) return;
        WalkAnnotation(widget, defaultResources);
    }

    private static readonly Regex DaFont = new(@"/([^\s/\[\]<>(){}%]+)\s+[-+0-9.]+\s+Tf", RegexOptions.CultureInvariant);

    private void RecordFieldText(PdfObject? daObj, PdfDictionary? defaultResources, PdfDictionary? fieldResources, PdfObject? valueObj)
    {
        if (valueObj == null || _document.Resolve(daObj ?? PdfNull.Instance) is not PdfString da) return;
        var text = new List<string>();
        CollectStrings(_document.Resolve(valueObj), text, 0);
        if (text.Count == 0) return;

        foreach (Match m in DaFont.Matches(da.Value))
        {
            var name = m.Groups[1].Value;
            foreach (var resources in new[] { fieldResources, defaultResources })
            {
                if (resources == null) continue;
                if (resources.ResolveDictionary(_document, "Font") is not { } fonts) continue;
                if (fonts.ResolveDictionary(_document, name) is not { } font) continue;
                var key = KeyOf(font, fonts.GetOptional(name));
                if (!FieldText.TryGetValue(key, out var set)) FieldText[key] = set = new HashSet<int>();
                foreach (var s in text)
                    for (var i = 0; i < s.Length; i++)
                    {
                        var cp = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])
                            ? char.ConvertToUtf32(s[i], s[++i]) : s[i];
                        set.Add(cp);
                    }
            }
        }
    }

    private void CollectStrings(PdfObject obj, List<string> into, int depth)
    {
        if (depth > 8) return;
        switch (obj)
        {
            case PdfString s:
                into.Add(s.Value);
                break;
            case PdfArray a:
                foreach (var item in a) CollectStrings(_document.Resolve(item), into, depth + 1);
                break;
            case PdfStream stream when depth == 0:
                // A rich-text or long value held in a stream (§12.7.4.3).
                if (!stream.IsFiltered || stream.TryEnsureDecoded())
                    into.Add(System.Text.Encoding.Latin1.GetString(stream.DecodedData));
                break;
        }
    }

    private void Record(ContentStreamWalker walker, in WalkedGlyph glyph)
    {
        if (walker.CurrentFont is not { } font) return;
        var key = KeyFor(font, walker, glyph.FontName);
        if (!Fonts.TryGetValue(key, out var use)) Fonts[key] = use = new FontUse(font);
        use.Font = font;
        use.Shown++;
        use.Codes.Add(glyph.CharCode);
        use.Cids.Add(glyph.Cid);
        use.Unicode.TryAdd(glyph.CharCode, glyph.Unicode);
        use.CodeToCid.TryAdd(glyph.CharCode, glyph.Cid);
        if (_shows != null) NotePlace(_shows, key, walker, in glyph);
    }

    private void NotePlace(TextShows shows, object key, ContentStreamWalker walker, in WalkedGlyph glyph)
    {
        if (!shows.Places.TryGetValue(_walking.Place, out var places)) shows.Places[_walking.Place] = places = [];
        if (!places.TryAdd(walker.SourcePosition, key) && !places[walker.SourcePosition].Equals(key))
        {
            shows.Fixed.Add(key);
            shows.Fixed.Add(places[walker.SourcePosition]);
        }
        if (!_walking.OwnFonts
            || glyph is { ByteLength: 1, CharCode: 32 } && glyph.Unicode != " " && walker.TextParameters.WordSpacing != 0)
            shows.Fixed.Add(key);
    }

    private void OnOperator(string name, List<PdfObject> operands, ContentStreamWalker walker)
    {
        switch (name)
        {
            case "Do":
                if (operands.Count >= 1 && operands[0] is PdfName xName &&
                    walker.ResolveXObject(xName.Value) is PdfStream form && form.ResolveName(_document, "Subtype") == "Form")
                    RunForm(walker, form, fromIdentityCtm: false);
                break;
            case "scn":
            case "SCN":
                if (operands.Count >= 1 && operands[^1] is PdfName patternName &&
                    walker.ResolveResource("Pattern", patternName.Value) is PdfStream pattern &&
                    pattern.ResolveInt(_document, "PatternType", 0) == 1)
                    Note(pattern, walker, null);
                break;
            case "gs":
                if (operands.Count >= 1 && operands[0] is PdfName gsName &&
                    walker.ResolveResource("ExtGState", gsName.Value) is PdfDictionary gs &&
                    gs.ResolveDictionary(_document, "SMask") is { } smask &&
                    smask.ResolveStream(_document, "G") is { } group)
                    Note(group, walker, null);
                break;
        }
    }

    private void OnTextShow(ContentStreamWalker walker)
    {
        var font = walker.CurrentFont;
        if (font == null || font.ResolveName(_document, "Subtype") != "Type3" || !_type3Seen.Add(font)) return;
        if (font.ResolveDictionary(_document, "CharProcs") is not { } procs) return;
        var fontResources = font.ResolveDictionary(_document, "Resources");
        foreach (var value in procs.Values)
            if (_document.Resolve(value) is PdfStream proc)
                Note(proc, walker, fontResources);
    }

    private void Note(PdfStream stream, ContentStreamWalker walker, PdfDictionary? extra)
    {
        if (_nestedSeen.Add(stream))
            _nested.Add((stream, walker.ActiveResources.FirstOrDefault(), extra));
    }

    private void DrainNested()
    {
        var page = _page ?? (_document.PageCount > 0 ? _document.GetPage(1) : null);
        if (page == null) return;
        for (var i = 0; i < _nested.Count; i++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var (stream, scope, extra) = _nested[i];
            var walker = new ContentStreamWalker(Array.Empty<byte>(), page);
            if (scope != null) walker.PushResources(scope);
            if (extra != null) walker.PushResources(extra);
            RunForm(walker, stream, fromIdentityCtm: true);
        }
        _nested.Clear();
    }

    private void RunForm(ContentStreamWalker walker, PdfStream stream, bool fromIdentityCtm)
    {
        var resources = stream.ResolveDictionary(_document, "Resources");
        if (_formPath.Count >= MaxFormDepth || !_formPath.Add(stream))
            return;
        var around = _walking;
        try
        {
            if (stream.IsFiltered && !stream.TryEnsureDecoded())
            {
                MarkUncertain(resources);
                foreach (var scope in walker.ActiveResources) MarkUncertain(scope);
                return;
            }
            if (!_formRuns.TryRun(stream, stream.DecodedData.Length))
                return; // the earlier runs of the same form noted what it shows
            _walking = (stream, resources != null);
            var sink = new UsageSink(this, walker);
            walker.RunNested(stream.DecodedData, resources, null, fromIdentityCtm, ref sink);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            MarkUncertain(resources);
            foreach (var scope in walker.ActiveResources) MarkUncertain(scope);
        }
        finally
        {
            _walking = around;
            _formPath.Remove(stream);
        }
    }

    private void MarkUncertain(PdfDictionary? resources)
    {
        if (resources == null) return;
        if (resources.ResolveDictionary(_document, "Font") is not { } fonts) return;
        foreach (var value in fonts.Values)
            if (_document.Resolve(value) is PdfDictionary font)
                Uncertain.Add(KeyOf(font, value));
    }

    private readonly struct UsageSink(FontGlyphUsage owner, ContentStreamWalker walker) : IContentStreamSink
    {
        public void OnOperator(string name, List<PdfObject> operands) => owner.OnOperator(name, operands, walker);
        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnTextShowBegin() => owner.OnTextShow(walker);
        public void OnStringBegin() { }
        public void OnGlyph(in WalkedGlyph glyph) => owner.Record(walker, in glyph);
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(System.ReadOnlySpan<byte> skipped) { }
    }
}
