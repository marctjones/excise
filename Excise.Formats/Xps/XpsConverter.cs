using System.Globalization;
using System.Xml.Linq;
using Excise.Core;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Formats.Shared;

namespace Excise.Formats.Xps;

/// <summary>
/// Makes a PDF document of an XPS or OpenXPS one: a page for each page, with its text, links and
/// bookmarks. See README.md for the sources and for what is left out.
/// </summary>
internal sealed class XpsConverter
{
    /// <summary>XPS counts in 1/96 inch and PDF in 1/72.</summary>
    private const double PointsPerUnit = 0.75;

    /// <summary>US Letter, for a page that does not say its size.</summary>
    private const double DefaultWidth = 816, DefaultHeight = 1056;

    /// <summary>The largest page side, in units: a page of a kilometre is damage, not a drawing.</summary>
    private const double MaxSide = 4_000_000;

    private readonly ZipPackage _package;
    private readonly PackageLimits _limits;

    private XpsConverter(ZipPackage package, PackageLimits limits) => (_package, _limits) = (package, limits);

    /// <summary>A page as its document lists it.</summary>
    /// <param name="Document">The FixedDocument part.</param>
    /// <param name="Part">The FixedPage part; null when the reference leads nowhere.</param>
    /// <param name="Content">The PageContent element.</param>
    private sealed record Page(string Document, string? Part, XElement Content);

    /// <summary>Microsoft's own format, and the Ecma standard made from it that Windows writes since version 8.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".xps", ".oxps"];

    /// <summary>The pages of the file as a new PDF document.</summary>
    /// <param name="path">The .xps or .oxps file.</param>
    /// <param name="cancellation">Stops the work between elements.</param>
    /// <param name="limits">Other limits than the usual ones, for tests.</param>
    /// <exception cref="InvalidDataException">
    /// It is not an XPS document, or a damaged or oversized one. The message is for the user.
    /// </exception>
    public static PdfDocument ToDocument(
        string path, CancellationToken cancellation = default, PackageLimits? limits = null) =>
        Run(path, limits ?? PackageLimits.Default, converter => converter.Convert(cancellation));

    /// <summary>How many pages <see cref="ToDocument"/> makes, without drawing them.</summary>
    /// <exception cref="InvalidDataException">As for <see cref="ToDocument"/>.</exception>
    public static int CountPages(string path) => Run(path, PackageLimits.Default, converter => converter.ReadPages().Count);

    /// <summary>How many digital signatures the file holds. None of them is checked.</summary>
    /// <exception cref="InvalidDataException">As for <see cref="ToDocument"/>.</exception>
    public static int CountSignatures(string path) => Run(path, PackageLimits.Default, converter => converter.Signatures());

    private static T Run<T>(string path, PackageLimits limits, Func<XpsConverter, T> work)
    {
        var name = Path.GetFileName(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            using var package = new ZipPackage(file, limits);
            return work(new XpsConverter(package, limits));
        }
        catch (PackageLimitException ex)
        {
            throw new InvalidDataException($"{name} is too large or complex: {ex.Message}.", ex);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            throw new InvalidDataException($"{name} is damaged or isn't an XPS document Excise can read.", ex);
        }
    }

    // ── What the file lists ─────────────────────────────────────────────────

    private List<Page> ReadPages()
    {
        var pages = new List<Page>();
        foreach (var document in Documents())
        {
            foreach (var content in XpsMarkup.Children(_package.ReadXml(document)).Where(e => e.Name.LocalName == "PageContent"))
            {
                var part = ZipPackage.Resolve(document, (string?)content.Attribute("Source"));
                pages.Add(new Page(document, part != null && _package.Has(part) ? part : null, content));
                if (pages.Count > _limits.Pages)
                    throw new PackageLimitException("it has too many pages");
            }
        }
        return pages.Count > 0 ? pages : throw new InvalidDataException("The document has no pages.");
    }

    /// <summary>The FixedDocument parts, in order.</summary>
    private List<string> Documents()
    {
        var sequence = _package.Related("/", "fixedrepresentation").FirstOrDefault()
            ?? throw new InvalidDataException("The package has no fixed representation.");
        return XpsMarkup.Children(_package.ReadXml(sequence))
            .Where(e => e.Name.LocalName == "DocumentReference")
            .Select(e => ZipPackage.Resolve(sequence, (string?)e.Attribute("Source")))
            .OfType<string>()
            .Where(_package.Has)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The signatures that the package's signature origin lists (ISO/IEC 29500-2, digital signatures). A list that
    /// can't be read counts as one, because only a signed file has it. Places where somebody is asked to sign are not signatures.
    /// </summary>
    private int Signatures()
    {
        try
        {
            return _package.Related("/", "digital-signature/origin")
                .SelectMany(origin => _package.Related(origin, "digital-signature/signature"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
        }
        catch (InvalidDataException)
        {
            return 1;
        }
    }

    // ── Pages ───────────────────────────────────────────────────────────────

    private PdfDocument Convert(CancellationToken cancellation)
    {
        var pages = ReadPages();
        var document = PdfDocument.CreateNew();
        try
        {
            var budget = new DrawingBudget(_limits, cancellation);
            var painter = new XpsPainter(document, _package, budget);
            var navigation = new XpsNavigation(document);
            foreach (var page in pages)
            {
                budget.StartPage();
                var number = AddPage(document, page, painter, budget);
                navigation.AddPage(page.Document, page.Part, number, painter.Names, painter.Links, LinkTargets(page.Content));
            }
            painter.Finish();
            foreach (var fixedDocument in pages.Select(p => p.Document).Distinct(StringComparer.OrdinalIgnoreCase))
                AddOutline(navigation, fixedDocument);
            navigation.Finish();
            ReadProperties(document);
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private int AddPage(PdfDocument document, Page page, XpsPainter painter, DrawingBudget budget)
    {
        painter.Names.Clear();
        painter.Links.Clear();
        XElement? markup = null;
        try
        {
            markup = page.Part == null ? null : _package.ReadXml(page.Part);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
        {
            // Told on the page.
        }

        double width = Side(markup, page.Content, "Width", DefaultWidth), height = Side(markup, page.Content, "Height", DefaultHeight);
        var area = new PageBounds(0, 0, width, height);
        var toPage = new ContentTransform(PointsPerUnit, 0, 0, -PointsPerUnit, 0, height * PointsPerUnit);
        // The stream starts in PDF coordinates, and the page's first operator turns them into XPS ones.
        var canvas = NewCanvas();
        var isWhole = false;
        if (markup != null)
        {
            try
            {
                painter.DrawPage(markup, page.Part!, canvas);
                isWhole = true;
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
            {
                // Half a page could pass for a whole one, so it starts again with the message.
                canvas = NewCanvas();
                painter.Names.Clear();
                painter.Links.Clear();
            }
        }
        if (!isWhole)
            PageNote.Draw(canvas, document, area, "This page is damaged, and Excise can't show it.");

        var added = document.Pages.AddBlank(width * PointsPerUnit, height * PointsPerUnit);
        added.Dictionary["Resources"] = canvas.Resources;
        added.Dictionary["Contents"] = document.AddIndirectObject(PdfStream.CreateCompressed(canvas.Content));
        if (document.PageCount == 1 && markup?.Attribute(XNamespace.Xml + "lang")?.Value is { Length: > 0 } language && language != "und")
            document.Catalog.SetString("Lang", language);
        return document.PageCount;

        ContentCanvas NewCanvas()
        {
            var fresh = new ContentCanvas(document, budget, area.Through(toPage), ContentTransform.Identity);
            fresh.Concatenate(toPage);
            return fresh;
        }
    }

    private static double Side(XElement? page, XElement content, string attribute, double otherwise)
    {
        var side = page == null ? 0 : MarkupNumbers.Number(page, attribute, 0);
        if (side <= 0)
            side = MarkupNumbers.Number(content, attribute, 0);
        return side > 0 ? Math.Min(side, MaxSide) : otherwise;
    }

    private static IEnumerable<string> LinkTargets(XElement content) =>
        XpsMarkup.Children(content).Where(e => e.Name.LocalName == "PageContent.LinkTargets")
            .SelectMany(XpsMarkup.Children)
            .Select(e => (string?)e.Attribute("Name"))
            .OfType<string>();

    // ── The rest ────────────────────────────────────────────────────────────

    private void AddOutline(XpsNavigation navigation, string fixedDocument)
    {
        try
        {
            if (_package.Related(fixedDocument, "documentstructure").FirstOrDefault() is not { } part)
                return;
            foreach (var entry in _package.ReadXml(part).Descendants().Where(e => e.Name.LocalName == "OutlineEntry"))
            {
                navigation.AddBookmark((string?)entry.Attribute("Description") ?? "", (int)MarkupNumbers.Number(entry, "OutlineLevel", 1),
                    (string?)entry.Attribute("OutlineTarget"), part, fixedDocument);
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
        {
            // The pages are worth showing without their bookmarks.
        }
    }

    /// <summary>The title, author and dates, from the package's core properties.</summary>
    private void ReadProperties(PdfDocument document)
    {
        try
        {
            if (_package.Related("/", "core-properties").FirstOrDefault() is not { } part)
                return;
            foreach (var property in _package.ReadXml(part).Elements().Where(e => !string.IsNullOrWhiteSpace(e.Value)))
            {
                var value = property.Value.Trim();
                switch (property.Name.LocalName)
                {
                    case "title": document.SetTitle(value); break;
                    case "creator": document.SetAuthor(value); break;
                    case "subject": document.SetSubject(value); break;
                    case "keywords": document.SetKeywords(value); break;
                    case "created": SetDate(document, "CreationDate", value); break;
                    case "modified": SetDate(document, "ModDate", value); break;
                }
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
        {
            // The pages are worth showing without their properties.
        }
    }

    private static void SetDate(PdfDocument document, string key, string value)
    {
        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
            document.Info?.SetString(key, date.UtcDateTime.ToString("'D:'yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture));
    }
}
