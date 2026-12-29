namespace Excise.TestSupport;

/// <summary>Collects the objects of a PDF one by one, and numbers them. <see cref="RawPdf"/> writes the file.</summary>
internal sealed class RawPdfObjects
{
    private readonly List<string> _bodies = [];

    public int Count => _bodies.Count;

    /// <summary>
    /// Adds an object and returns its number. With <paramref name="stream"/> it is a stream object, whose
    /// dictionary gets a /Length.
    /// </summary>
    public int Add(string dictionary, byte[]? stream = null)
    {
        _bodies.Add(Body(dictionary, stream));
        return _bodies.Count;
    }

    /// <summary>Keeps a number for an object that <see cref="Set"/> writes later.</summary>
    public int Reserve() => Add("null");

    public void Set(int number, string dictionary, byte[]? stream = null) => _bodies[number - 1] = Body(dictionary, stream);

    public byte[] Build(int root = 1, string trailer = "") => RawPdf.FromObjects(_bodies, trailer, root: root);

    private static string Body(string dictionary, byte[]? stream) =>
        stream == null ? dictionary : RawPdf.Stream(stream, dictionary.Trim()[2..^2]);
}
