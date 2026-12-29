using System.Globalization;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Formats.Shared;

/// <summary>Counts what a document draws, and stops it at the limits.</summary>
internal sealed class DrawingBudget(PackageLimits limits, CancellationToken cancellation)
{
    /// <summary>Stops the longer steps in between.</summary>
    public CancellationToken Cancellation => cancellation;

    private int _elements, _depth;
    private long _characters;

    public void CountElement()
    {
        cancellation.ThrowIfCancellationRequested();
        if (++_elements > limits.Elements)
            throw new PackageLimitException("it draws too many elements");
    }

    public void CountContent(int characters)
    {
        if ((_characters += characters) > limits.ContentCharacters)
            throw new PackageLimitException("it draws too much");
    }

    public void Enter()
    {
        if (++_depth > limits.Depth)
            throw new PackageLimitException("its content is nested too deeply");
    }

    public void Leave() => _depth--;

    /// <summary>A page that failed half way leaves no depth behind.</summary>
    public void StartPage() => _depth = 0;
}

/// <summary>
/// One PDF content stream being written: a page, a group or a tile. Coordinates are XPS ones, y down,
/// through the current transform.
/// </summary>
internal sealed class ContentCanvas
{
    private readonly PdfDocument _document;
    private readonly DrawingBudget _budget;
    private readonly StringBuilder _content = new();
    private readonly PdfDictionary _resources = new();
    private readonly Dictionary<(string Category, PdfReference Reference), string> _names = [];
    private readonly Stack<ContentTransform> _saved = new();
    private readonly PageBounds _area;

    /// <param name="document">The PDF the resources go to.</param>
    /// <param name="budget">What is left to write.</param>
    /// <param name="area">The part of the stream's own space that can show.</param>
    /// <param name="toPage">From the stream's own space to PDF page coordinates; null in a tile, which has no one place.</param>
    public ContentCanvas(PdfDocument document, DrawingBudget budget, PageBounds area, ContentTransform? toPage)
    {
        (_document, _budget, _area, StreamToPage) = (document, budget, area, toPage);
    }

    private ContentTransform? StreamToPage { get; }

    /// <summary>From the current coordinates to the stream's own space.</summary>
    public ContentTransform Transform { get; private set; } = ContentTransform.Identity;

    /// <summary>From the current coordinates to PDF page coordinates; null in a tile.</summary>
    public ContentTransform? ToPage => StreamToPage is { } toPage ? Transform.Multiply(toPage) : null;

    /// <summary>The part of the current coordinates that can show.</summary>
    public PageBounds VisibleArea => Transform.TryInvert(out var inverse) ? _area.Through(inverse) : PageBounds.Empty;

    public PdfDictionary Resources => _resources;

    public byte[] Content => Encoding.ASCII.GetBytes(_content.ToString());

    /// <summary>An operator with its numbers before it.</summary>
    public void Write(string op, params ReadOnlySpan<double> numbers)
    {
        var before = _content.Length;
        foreach (var number in numbers)
            _content.Append(Text(number)).Append(' ');
        _content.Append(op).Append('\n');
        _budget.CountContent(_content.Length - before);
    }

    public void WriteRaw(string text)
    {
        _content.Append(text).Append('\n');
        _budget.CountContent(text.Length + 1);
    }

    public static string Text(double number)
    {
        var text = number.ToString("0.########", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }

    public void Save()
    {
        _saved.Push(Transform);
        Write("q");
    }

    public void Restore()
    {
        Transform = _saved.Pop();
        Write("Q");
    }

    public void Concatenate(ContentTransform transform)
    {
        if (transform == ContentTransform.Identity)
            return;
        Transform = transform.Multiply(Transform);
        Write("cm", transform.A, transform.B, transform.C, transform.D, transform.E, transform.F);
    }

    /// <summary>The name of a resource of this stream, with its slash.</summary>
    public string Name(string category, PdfReference reference)
    {
        if (_names.TryGetValue((category, reference), out var name))
            return "/" + name;
        if (_resources.GetOptional(category) is not PdfDictionary entries)
            _resources[category] = entries = new PdfDictionary();
        name = category[..1] + (entries.Count + 1).ToString(CultureInfo.InvariantCulture);
        entries[name] = reference;
        _names.Add((category, reference), name);
        return "/" + name;
    }

    public void SetState(PdfDictionary state) => WriteRaw(Name("ExtGState", _document.AddIndirectObject(state)) + " gs");

    public void SetOpacity(double opacity)
    {
        if (opacity >= 1)
            return;
        var state = new PdfDictionary();
        state.SetNumber("ca", Math.Max(0, Math.Round(opacity, 4)));
        state.SetNumber("CA", Math.Max(0, Math.Round(opacity, 4)));
        SetState(state);
    }

    public void Path(IEnumerable<PathSegment> segments)
    {
        foreach (var segment in segments)
            Write(segment.Kind.ToString(), segment.Points);
    }

    /// <summary>The path as an outline, without the segments that are not stroked.</summary>
    public void Outline(MarkupPath geometry)
    {
        double[] start = [0, 0];
        var isWhole = true;
        foreach (var segment in geometry.Stroked)
        {
            if (segment.Kind == 'm')
                (start, isWhole) = (segment.Points, true);
            if (!segment.IsStroked)
            {
                isWhole = false;
                Write("m", segment.Points[^2], segment.Points[^1]);
            }
            else if (segment.Kind == 'h' && !isWhole)
            {
                Write("l", start);
            }
            else
            {
                Write(segment.Kind.ToString(), segment.Points);
            }
        }
    }

    public void Clip(MarkupPath geometry)
    {
        Path(geometry.Filled);
        Write(geometry.IsNonZero ? "W" : "W*");
        Write("n");
    }

    public void Clip(PageBounds bounds) => Clip(MarkupPath.Rectangle(bounds));

    /// <summary>A stream for a group over the current coordinates.</summary>
    public ContentCanvas NewGroup() => new(_document, _budget, VisibleArea, ToPage);

    /// <summary>A stream for a tile.</summary>
    public ContentCanvas NewTile(PageBounds area) => new(_document, _budget, area, null);

    /// <summary>This stream as a transparency group.</summary>
    public PdfReference ToGroup(string? colorSpace = null)
    {
        var form = PdfStream.CreateCompressed(Content);
        form.SetName("Type", "XObject");
        form.SetName("Subtype", "Form");
        form["BBox"] = PdfArray.FromRectangle(_area.Left, _area.Top, _area.Right, _area.Bottom);
        form["Resources"] = _resources;
        var group = new PdfDictionary();
        group.SetName("Type", "Group");
        group.SetName("S", "Transparency");
        if (colorSpace != null)
            group.SetName("CS", colorSpace);
        form["Group"] = group;
        return _document.AddIndirectObject(form);
    }
}
