using System.Collections;
using System.Text;

namespace Excise.Objects.Primitives;

/// <summary>
/// PDF dictionary object. Dictionaries are associative tables with name keys.
/// ISO 32000-2:2020 Section 7.3.7.
/// </summary>
public class PdfDictionary : PdfObject, IDictionary<PdfName, PdfObject>
{
    private readonly Dictionary<string, PdfObject> _items;

    /// <summary>
    /// Creates an empty PDF dictionary.
    /// </summary>
    public PdfDictionary()
    {
        _items = new Dictionary<string, PdfObject>();
    }

    /// <summary>
    /// Creates a PDF dictionary with the specified entries.
    /// </summary>
    public PdfDictionary(IEnumerable<KeyValuePair<PdfName, PdfObject>> entries)
    {
        _items = entries.ToDictionary(e => e.Key.Value, e => e.Value);
    }

    /// <inheritdoc />
    public override PdfObjectType ObjectType => PdfObjectType.Dictionary;

    /// <summary>
    /// Number of entries in the dictionary.
    /// </summary>
    public int Count => _items.Count;

    /// <inheritdoc />
    public bool IsReadOnly => false;

    /// <summary>
    /// Get the keys in the dictionary.
    /// </summary>
    public ICollection<PdfName> Keys => _items.Keys.Select(k => new PdfName(k)).ToList();

    /// <summary>
    /// Get the values in the dictionary.
    /// </summary>
    public ICollection<PdfObject> Values => _items.Values;

    /// <summary>
    /// Get or set an entry by name.
    /// </summary>
    public PdfObject this[PdfName key]
    {
        get => _items.TryGetValue(key.Value, out var value) ? value : throw new KeyNotFoundException($"Key /{key.Value} not found");
        set
        {
            Touch();
            if (value is null or PdfNull)
                _items.Remove(key.Value);
            else
                _items[key.Value] = value;
        }
    }

    /// <summary>
    /// Get or set an entry by string name.
    /// </summary>
    public PdfObject this[string key]
    {
        get => _items.TryGetValue(key, out var value) ? value : throw new KeyNotFoundException($"Key /{key} not found");
        set
        {
            Touch();
            if (value is null or PdfNull)
                _items.Remove(key);
            else
                _items[key] = value;
        }
    }

    /// <summary>
    /// Check if the dictionary contains a key.
    /// </summary>
    public bool ContainsKey(PdfName key) => _items.ContainsKey(key.Value);

    /// <summary>
    /// Check if the dictionary contains a key by string.
    /// </summary>
    public bool ContainsKey(string key) => _items.ContainsKey(key);

    /// <summary>
    /// Try to get a value by name.
    /// </summary>
    public bool TryGetValue(PdfName key, out PdfObject value) =>
        _items.TryGetValue(key.Value, out value!);

    /// <summary>
    /// Try to get a value by string name.
    /// </summary>
    public bool TryGetValue(string key, out PdfObject value) =>
        _items.TryGetValue(key, out value!);

    /// <summary>
    /// Get an optional value, returning null if not found.
    /// </summary>
    public PdfObject? GetOptional(string key) =>
        _items.TryGetValue(key, out var value) ? value : null;

    /// <summary>
    /// Get a value cast to the specified type.
    /// </summary>
    public T Get<T>(string key) where T : PdfObject =>
        _items.TryGetValue(key, out var value) && value is T t
            ? t
            : throw new KeyNotFoundException($"Key /{key} not found or not of type {typeof(T).Name}");

    /// <summary>
    /// Try to get a value cast to the specified type.
    /// </summary>
    public T? TryGet<T>(string key) where T : PdfObject =>
        _items.TryGetValue(key, out var value) ? value as T : null;

    // The GetDirect... readers take only a value written in place. In a file, any value may be an object of its own
    // (15 0 R); it then counts as missing here. For a dictionary from a file use ResolveNumber(document, key) and the
    // like, in PdfDictionaryResolveExtensions (#3018).

    /// <summary>
    /// The number written in place at <paramref name="key"/>. Does not follow a reference: see <c>ResolveNumber</c>.
    /// </summary>
    public double GetDirectNumber(string key) =>
        _items.TryGetValue(key, out var value)
            ? value.GetNumber()
            : throw new KeyNotFoundException($"Key /{key} not found");

    /// <summary>
    /// The number written in place at <paramref name="key"/>, or <paramref name="defaultValue"/>, also when the value is a
    /// reference: see <c>ResolveNumber</c>.
    /// </summary>
    public double GetDirectNumber(string key, double defaultValue) =>
        _items.TryGetValue(key, out var value) && value.TryGetNumber(out var n)
            ? n
            : defaultValue;

    /// <summary>
    /// The number written in place at <paramref name="key"/>, without its fraction. Does not follow a reference: see <c>ResolveInt</c>.
    /// </summary>
    public int GetDirectInt(string key) =>
        _items.TryGetValue(key, out var value)
            ? value.GetInt()
            : throw new KeyNotFoundException($"Key /{key} not found");

    /// <summary>
    /// The number written in place at <paramref name="key"/>, without its fraction, or <paramref name="defaultValue"/>, also
    /// when the value is a reference: see <c>ResolveInt</c>.
    /// </summary>
    public int GetDirectInt(string key, int defaultValue) =>
        _items.TryGetValue(key, out var value) && value.TryGetNumber(out var n)
            ? (int)n
            : defaultValue;

    /// <summary>
    /// The string written in place at <paramref name="key"/>. Does not follow a reference: see <c>ResolveString</c>.
    /// </summary>
    public string GetDirectString(string key) =>
        _items.TryGetValue(key, out var value) && value is PdfString s
            ? s.Value
            : throw new KeyNotFoundException($"Key /{key} not found or not a string");

    /// <summary>
    /// The string written in place at <paramref name="key"/>, or null, also when the value is a reference: see <c>ResolveString</c>.
    /// </summary>
    public string? GetDirectStringOrNull(string key) =>
        _items.TryGetValue(key, out var value) && value is PdfString s ? s.Value : null;

    /// <summary>
    /// Try to get the string written in place at <paramref name="key"/>. False for a reference: see <c>ResolveString</c>.
    /// </summary>
    public bool TryGetDirectString(string key, out string value)
    {
        if (_items.TryGetValue(key, out var obj) && obj is PdfString s)
        {
            value = s.Value;
            return true;
        }

        value = string.Empty;
        return false;
    }

    /// <summary>
    /// The name written in place at <paramref name="key"/>, without its slash. Does not follow a reference: see <c>ResolveName</c>.
    /// </summary>
    public string GetDirectName(string key) =>
        _items.TryGetValue(key, out var value) && value is PdfName n
            ? n.Value
            : throw new KeyNotFoundException($"Key /{key} not found or not a name");

    /// <summary>
    /// The name written in place at <paramref name="key"/>, without its slash, or null, also when the value is a reference:
    /// see <c>ResolveName</c>.
    /// </summary>
    public string? GetDirectNameOrNull(string key) =>
        _items.TryGetValue(key, out var value) && value is PdfName n ? n.Value : null;

    /// <summary>
    /// The boolean written in place at <paramref name="key"/>, or <paramref name="defaultValue"/>, also when the value is a
    /// reference: see <c>ResolveBool</c>.
    /// </summary>
    public bool GetDirectBool(string key, bool defaultValue = false) =>
        _items.TryGetValue(key, out var value) && value is PdfBoolean b
            ? b.Value
            : defaultValue;

    /// <summary>
    /// The array written in place at <paramref name="key"/>. Does not follow a reference: see <c>ResolveArray</c>.
    /// </summary>
    public PdfArray GetDirectArray(string key) =>
        _items.TryGetValue(key, out var value) && value is PdfArray a
            ? a
            : throw new KeyNotFoundException($"Key /{key} not found or not an array");

    /// <summary>
    /// The DIRECT array at <paramref name="key"/> — does NOT follow an indirect
    /// reference.
    ///
    /// <para>⚠️ Renamed from <c>GetArrayOrNull</c> in #1050. A value of
    /// <c>15 0 R</c> returns null here, indistinguishable from the key being
    /// absent, and that silence caused a redaction leak (#1040). If the
    /// dictionary came from a parsed document, you almost certainly want
    /// <c>ResolveArray(doc, key)</c> instead. This overload is correct only for
    /// dictionaries this process built itself.</para>
    /// </summary>
    public PdfArray? GetDirectArrayOrNull(string key) =>
        _items.TryGetValue(key, out var value) && value is PdfArray a ? a : null;

    /// <summary>
    /// Try to get the array written in place at <paramref name="key"/>. False for a reference: see <c>ResolveArray</c>.
    /// </summary>
    public bool TryGetDirectArray(string key, out PdfArray value)
    {
        if (_items.TryGetValue(key, out var obj) && obj is PdfArray a)
        {
            value = a;
            return true;
        }

        value = null!;
        return false;
    }

    /// <summary>
    /// The dictionary written in place at <paramref name="key"/>. Does not follow a reference: see <c>ResolveDictionary</c>.
    /// </summary>
    public PdfDictionary GetDirectDictionary(string key) =>
        _items.TryGetValue(key, out var value) && value is PdfDictionary d
            ? d
            : throw new KeyNotFoundException($"Key /{key} not found or not a dictionary");

    /// <summary>
    /// The DIRECT dictionary at <paramref name="key"/> — does NOT follow an
    /// indirect reference.
    ///
    /// <para>⚠️ Renamed from <c>GetDictionaryOrNull</c> in #1050, for the same
    /// reason as <see cref="GetDirectArrayOrNull"/>: <c>15 0 R</c> reads as
    /// absent. #1040 leaked a real name because two call sites used the old
    /// name on <c>/Resources /XObject</c>. Prefer
    /// <c>ResolveDictionary(doc, key)</c> on anything parsed from a file.</para>
    /// </summary>
    public PdfDictionary? GetDirectDictionaryOrNull(string key) =>
        _items.TryGetValue(key, out var value) && value is PdfDictionary d ? d : null;

    /// <summary>
    /// Get a reference value.
    /// </summary>
    public PdfReference GetReference(string key) =>
        _items.TryGetValue(key, out var value) && value is PdfReference r
            ? r
            : throw new KeyNotFoundException($"Key /{key} not found or not a reference");

    /// <summary>
    /// Get an optional reference value.
    /// </summary>
    public PdfReference? GetReferenceOrNull(string key) =>
        _items.TryGetValue(key, out var value) && value is PdfReference r ? r : null;

    /// <summary>
    /// Add an entry.
    /// </summary>
    public void Add(PdfName key, PdfObject value)
    {
        if (value is null or PdfNull)
            return; // Don't add null values
        Touch();
        _items.Add(key.Value, value);
    }

    /// <summary>
    /// Add an entry by string key.
    /// </summary>
    public void Add(string key, PdfObject value)
    {
        if (value is null or PdfNull)
            return;
        Touch();
        _items.Add(key, value);
    }

    /// <summary>
    /// Set an entry (add or update).
    /// </summary>
    public void Set(string key, PdfObject value)
    {
        Touch();
        if (value is null or PdfNull)
            _items.Remove(key);
        else
            _items[key] = value;
    }

    /// <summary>
    /// Set a name entry.
    /// </summary>
    public void SetName(string key, string value) { Touch(); _items[key] = new PdfName(value); }

    /// <summary>
    /// Set a string entry.
    /// </summary>
    public void SetString(string key, string value) { Touch(); _items[key] = new PdfString(value); }

    /// <summary>
    /// Set a number entry.
    /// </summary>
    public void SetNumber(string key, double value) { Touch(); _items[key] = new PdfReal(value); }

    /// <summary>
    /// Set an integer entry.
    /// </summary>
    public void SetInt(string key, int value) { Touch(); _items[key] = new PdfInteger(value); }

    /// <summary>
    /// Set a boolean entry.
    /// </summary>
    public void SetBool(string key, bool value) { Touch(); _items[key] = PdfBoolean.Get(value); }

    /// <summary>
    /// Remove an entry by name.
    /// </summary>
    public bool Remove(PdfName key) { Touch(); return _items.Remove(key.Value); }

    /// <summary>
    /// Remove an entry by string key.
    /// </summary>
    public bool Remove(string key) { Touch(); return _items.Remove(key); }

    /// <summary>
    /// Remove an entry.
    /// </summary>
    bool IDictionary<PdfName, PdfObject>.Remove(PdfName key) => Remove(key);

    /// <summary>
    /// Clear all entries.
    /// </summary>
    public void Clear() { Touch(); _items.Clear(); }

    /// <summary>
    /// True while this object is byte-for-byte what was parsed from the file: set
    /// by the parser when it finished reading a dictionary and by the store when it
    /// caches a parsed object, cleared by every mutator here and by <see cref="PdfStream"/>'s byte
    /// writers. Never true for a constructed object. The store's cache
    /// eviction (F3, #1207) is allowed only on a pristine object, because the
    /// next resolve re-parses from the file and would silently undo any edit —
    /// the cache is the only place an edit lives before a save.
    /// </summary>
    internal bool IsPristine { get; private set; }

    internal void MarkPristine() => IsPristine = true;

    /// <summary>
    /// Whether this object and everything written inside it is what the parser read (#2664).
    /// <see cref="IsPristine"/> alone misses an edit to a list or dictionary inside the object.
    /// </summary>
    internal bool IsPristineThroughout => IsPristine && ArePristine(_items.Values);

    /// <summary>
    /// Mark this object and everything written inside it as what the file says, after the store
    /// rewrote values in it while reading it (decryption).
    /// </summary>
    internal static void MarkPristineThroughout(PdfObject obj)
    {
        switch (obj)
        {
            case PdfDictionary dictionary:
                dictionary.MarkPristine();
                foreach (var value in dictionary._items.Values)
                {
                    if (value is not PdfStream)
                        MarkPristineThroughout(value);
                }
                break;
            case PdfArray array:
                array.MarkPristine();
                foreach (var value in array)
                {
                    if (value is not PdfStream)
                        MarkPristineThroughout(value);
                }
                break;
        }
    }

    /// <summary>
    /// No value in <paramref name="values"/> was edited. A stream among them is an object of its own that
    /// the store put in place of the reference to it (/JBIG2Globals), so it does not count.
    /// </summary>
    internal static bool ArePristine(IEnumerable<PdfObject> values)
    {
        foreach (var value in values)
        {
            if (value is PdfStream)
                continue;
            if (value is PdfDictionary { IsPristineThroughout: false } or PdfArray { IsPristineThroughout: false })
                return false;
        }
        return true;
    }

    /// <summary>
    /// How many times this object has been written since it was built: every
    /// mutator here and every <see cref="PdfStream"/> byte writer counts. A
    /// cache of something derived from the object (the renderer's kept fonts,
    /// #2519) compares it to tell whether what it read is still what is there.
    /// </summary>
    internal int MutationCount { get; private set; }

    /// <summary>Every mutator calls this first.</summary>
    private protected void Touch()
    {
        IsPristine = false;
        MutationCount++;
    }

    /// <summary>
    /// Check if contains an entry.
    /// </summary>
    bool ICollection<KeyValuePair<PdfName, PdfObject>>.Contains(KeyValuePair<PdfName, PdfObject> item) =>
        _items.TryGetValue(item.Key.Value, out var value) && Equals(value, item.Value);

    /// <summary>
    /// Add an entry.
    /// </summary>
    void ICollection<KeyValuePair<PdfName, PdfObject>>.Add(KeyValuePair<PdfName, PdfObject> item) =>
        Add(item.Key, item.Value);

    /// <summary>
    /// Remove an entry.
    /// </summary>
    bool ICollection<KeyValuePair<PdfName, PdfObject>>.Remove(KeyValuePair<PdfName, PdfObject> item)
    {
        Touch();
        return _items.Remove(item.Key.Value);
    }

    /// <summary>
    /// Copy to array.
    /// </summary>
    void ICollection<KeyValuePair<PdfName, PdfObject>>.CopyTo(KeyValuePair<PdfName, PdfObject>[] array, int arrayIndex)
    {
        foreach (var kvp in _items)
        {
            array[arrayIndex++] = new KeyValuePair<PdfName, PdfObject>(new PdfName(kvp.Key), kvp.Value);
        }
    }

    /// <inheritdoc />
    public IEnumerator<KeyValuePair<PdfName, PdfObject>> GetEnumerator()
    {
        foreach (var kvp in _items)
        {
            yield return new KeyValuePair<PdfName, PdfObject>(new PdfName(kvp.Key), kvp.Value);
        }
    }

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc />
    public override string ToString()
    {
        var sb = new StringBuilder("<<\n");
        foreach (var kvp in _items.OrderBy(k => k.Key))
        {
            sb.Append("  /").Append(kvp.Key).Append(' ').Append(kvp.Value).Append('\n');
        }
        sb.Append(">>");
        return sb.ToString();
    }

    /// <summary>
    /// Create a copy of this dictionary.
    /// </summary>
    public PdfDictionary Clone()
    {
        var clone = new PdfDictionary();
        foreach (var kvp in _items)
        {
            clone._items[kvp.Key] = kvp.Value; // Shallow copy
        }
        return clone;
    }
}
