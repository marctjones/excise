using System.Collections;

namespace Excise.Core.Primitives;

/// <summary>
/// PDF array object. Arrays are one-dimensional collections of objects.
/// ISO 32000-2:2020 Section 7.3.6.
/// </summary>
public sealed class PdfArray : PdfObject, IList<PdfObject>
{
    private readonly List<PdfObject> _items;

    /// <summary>
    /// Creates an empty PDF array.
    /// </summary>
    public PdfArray()
    {
        _items = new List<PdfObject>();
    }

    /// <summary>
    /// Creates a PDF array with the specified items.
    /// </summary>
    public PdfArray(IEnumerable<PdfObject> items)
    {
        _items = new List<PdfObject>(items);
    }

    /// <summary>
    /// Creates a PDF array with the specified items.
    /// </summary>
    public PdfArray(params PdfObject[] items)
    {
        _items = new List<PdfObject>(items);
    }

    /// <inheritdoc />
    public override PdfObjectType ObjectType => PdfObjectType.Array;

    /// <summary>
    /// How many times this array has been written since it was built; see
    /// <see cref="PdfDictionary.MutationCount"/> (#2519).
    /// </summary>
    internal int MutationCount { get; private set; }

    /// <summary>
    /// True while this array is what the parser read: set when it finished reading it, cleared by every
    /// mutator. See <see cref="PdfDictionary.IsPristine"/>.
    /// </summary>
    internal bool IsPristine { get; private set; }

    internal void MarkPristine() => IsPristine = true;

    /// <summary>Whether this array and everything written inside it is what the parser read (#2664).</summary>
    internal bool IsPristineThroughout => IsPristine && PdfDictionary.ArePristine(_items);

    private void Touch()
    {
        IsPristine = false;
        MutationCount++;
    }

    /// <summary>
    /// Number of items in the array.
    /// </summary>
    public int Count => _items.Count;

    /// <inheritdoc />
    public bool IsReadOnly => false;

    /// <summary>
    /// Get or set an item at the specified index.
    /// </summary>
    public PdfObject this[int index]
    {
        get => _items[index];
        set
        {
            Touch();
            _items[index] = value ?? PdfNull.Instance;
        }
    }

    /// <summary>
    /// Get an item cast to the specified type.
    /// </summary>
    public T Get<T>(int index) where T : PdfObject =>
        _items[index] as T ?? throw new InvalidCastException(
            $"Item at index {index} is {_items[index].ObjectType}, expected {typeof(T).Name}");

    /// <summary>
    /// Try to get an item cast to the specified type.
    /// </summary>
    public T? TryGet<T>(int index) where T : PdfObject =>
        index >= 0 && index < _items.Count ? _items[index] as T : null;

    /// <summary>
    /// The number written in place at the index. A reference is not followed and throws: use <c>document.Resolve(array[index])</c> for
    /// an array from a file.
    /// </summary>
    public double GetDirectNumber(int index) => _items[index].GetNumber();

    /// <summary>
    /// The number at <paramref name="index"/> of an array a file supplied, following an indirect
    /// reference (legal for any element, §7.3.6) when <paramref name="document"/> is given.
    /// <paramref name="fallback"/> when it is no number: one bad element must not cost the page.
    /// </summary>
    internal double NumberAt(int index, Document.PdfDocument? document, double fallback = 0)
    {
        var item = document?.Resolve(_items[index]) ?? _items[index];
        return item.TryGetNumber(out var value) ? value : fallback;
    }

    /// <summary>
    /// The number, without its fraction, written in place at the index. A reference is not followed and throws: use <c>document.Resolve(array[index])</c> for
    /// an array from a file.
    /// </summary>
    public int GetDirectInt(int index) => _items[index].GetInt();

    /// <summary>
    /// The string written in place at the index. A reference is not followed and throws: use <c>document.Resolve(array[index])</c> for
    /// an array from a file.
    /// </summary>
    public string GetDirectString(int index) => (_items[index] as PdfString)?.Value
        ?? throw new InvalidCastException($"Item at index {index} is not a string");

    /// <summary>
    /// The name written in place at the index. A reference is not followed and throws: use <c>document.Resolve(array[index])</c> for
    /// an array from a file.
    /// </summary>
    public string GetDirectName(int index) => (_items[index] as PdfName)?.Value
        ?? throw new InvalidCastException($"Item at index {index} is not a name");

    /// <summary>
    /// Add an item to the array.
    /// </summary>
    public void Add(PdfObject item)
    {
        Touch();
        _items.Add(item ?? PdfNull.Instance);
    }

    /// <summary>
    /// Add a number to the array.
    /// </summary>
    public void Add(int value) => Add((PdfObject)new PdfInteger(value));

    /// <summary>
    /// Add a number to the array.
    /// </summary>
    public void Add(double value) => Add((PdfObject)new PdfReal(value));

    /// <summary>
    /// Add a string to the array.
    /// </summary>
    public void Add(string value) => Add((PdfObject)new PdfString(value));

    /// <summary>
    /// Insert an item at the specified index.
    /// </summary>
    public void Insert(int index, PdfObject item)
    {
        Touch();
        _items.Insert(index, item ?? PdfNull.Instance);
    }

    /// <summary>
    /// Remove an item.
    /// </summary>
    public bool Remove(PdfObject item)
    {
        Touch();
        return _items.Remove(item);
    }

    /// <summary>
    /// Remove the item at the specified index.
    /// </summary>
    public void RemoveAt(int index)
    {
        Touch();
        _items.RemoveAt(index);
    }

    /// <summary>
    /// Clear all items.
    /// </summary>
    public void Clear()
    {
        Touch();
        _items.Clear();
    }

    /// <summary>
    /// Check if the array contains an item.
    /// </summary>
    public bool Contains(PdfObject item) => _items.Contains(item);

    /// <summary>
    /// Get the index of an item.
    /// </summary>
    public int IndexOf(PdfObject item) => _items.IndexOf(item);

    /// <summary>
    /// Copy to an array.
    /// </summary>
    public void CopyTo(PdfObject[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

    /// <inheritdoc />
    public IEnumerator<PdfObject> GetEnumerator() => _items.GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>
    /// Convert to an array of numbers (for rectangles, matrices, etc.).
    /// </summary>
    public double[] ToDoubleArray()
    {
        var result = new double[_items.Count];
        for (int i = 0; i < _items.Count; i++)
        {
            result[i] = _items[i].GetNumber();
        }
        return result;
    }

    /// <summary>
    /// Convert to an array of integers.
    /// </summary>
    public int[] ToIntArray()
    {
        var result = new int[_items.Count];
        for (int i = 0; i < _items.Count; i++)
        {
            result[i] = _items[i].GetInt();
        }
        return result;
    }

    /// <inheritdoc />
    public override string ToString()
    {
        return "[" + string.Join(" ", _items.Select(i => i.ToString())) + "]";
    }

    /// <summary>
    /// Create a PdfArray from numbers (for rectangles).
    /// </summary>
    public static PdfArray FromRectangle(double left, double bottom, double right, double top) =>
        new(new PdfReal(left), new PdfReal(bottom), new PdfReal(right), new PdfReal(top));

    /// <summary>
    /// Create a PdfArray from a matrix.
    /// </summary>
    public static PdfArray FromMatrix(double a, double b, double c, double d, double e, double f) =>
        new(new PdfReal(a), new PdfReal(b), new PdfReal(c), new PdfReal(d), new PdfReal(e), new PdfReal(f));
}
