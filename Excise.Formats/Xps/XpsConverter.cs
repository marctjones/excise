using System.Globalization;
using System.Xml.Linq;
using Excise.Core;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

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

    private readonly XpsPackage _package;
    private readonly XpsLimits _limits;

    private XpsConverter(XpsPackage package, XpsLimits limits) => (_package, _limits) = (package, limits);

    /// <summary>A page as its document lists it.</summary>
    /// <param name="Document">The FixedDocument part.</param>
    /// <param name="Part">The FixedPage part; null when the reference leads nowhere.</param>
    /// <param name="Content">The PageContent element.</param>
    private sealed record Page(string Document, string? Part, XElement Content);

    /// <summary>The pages of the file as a new PDF document.</summary>
    /// <param name="path">The .xps or .oxps file.</param>
    /// <param name="readPicture">Decodes the pictures in it.</param>
    /// <param name="cancellation">Stops the work between elements.</param>
    /// <param name="limits">Other limits than the usual ones, for tests.</param>
    /// <exception cref="InvalidDataException">
    /// It is not an XPS document, or a damaged or oversized one. The message is for the user.
    /// </exception>
    public static PdfDocument ToDocument(
        string path, XpsPictureReader readPicture, CancellationToken cancellation = default, XpsLimits? limits = null) =>
        Run(path, limits ?? XpsLimits.Default, converter => converter.Convert(readPicture, cancellation));

    /// <summary>How many pages <see cref="ToDocument"/> makes, without drawing them.</summary>
    /// <exception cref="InvalidDataException">As for <see cref="ToDocument"/>.</exception>
    public static int CountPages(string path) => Run(path, XpsLimits.Default, converter => converter.ReadPages().Count);

    /// <summary>How many digital signatures the file holds. None of them is checked.</summary>
    /// <exception cref="InvalidDataException">As for <see cref="ToDocument"/>.</exception>
    public static int CountSignatures(string path) => Run(path, XpsLimits.Default, converter => converter.Signatures());

    private static T Run<T>(string path, XpsLimits limits, Func<XpsConverter, T> work)
    {
        var name = Path.GetFileName(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            using var package = new XpsPackage(file, limits);
            return work(new XpsConverter(package, limits));
        }
        catch (XpsLimitException ex)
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
                var part = XpsPackage.Resolve(document, (string?)content.Attribute("Source"));
                pages.Add(new Page(document, part != null && _package.Has(part) ? part : null, content));
                if (pages.Count > _limits.Pages)
                    throw new XpsLimitException("it has too many pages");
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
            .Select(e => XpsPackage.Resolve(sequence, (string?)e.Attribute("Source")))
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

    private PdfDocument Convert(XpsPictureReader readPicture, CancellationToken cancellation)
    {
        var pages = ReadPages();
        var document = PdfDocument.CreateNew();
        try
        {
            var budget = new XpsBudget(_limits, cancellation);
            var painter = new XpsPainter(document, _package, budget, readPicture);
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

    private int AddPage(PdfDocument document, Page page, XpsPainter painter, XpsBudget budget)
    {
        painter.Names.Clear();
        painter.Links.Clear();
        XElement? markup = null;
        try
        {
            markup = page.Part == null ? null : _package.ReadXml(page.Part);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not XpsLimitException)
        {
            // Told on the page.
        }

        double width = Side(markup, page.Content, "Width", DefaultWidth), height = Side(markup, page.Content, "Height", DefaultHeight);
        var area = new XpsBounds(0, 0, width, height);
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
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not XpsLimitException)
            {
                // Half a page could pass for a whole one, so it starts again with the message.
                canvas = NewCanvas();
                painter.Names.Clear();
                painter.Links.Clear();
            }
        }
        if (!isWhole)
            XpsNote.Draw(canvas, document, area, "This page is damaged, and Excise can't show it.");

        var added = document.Pages.AddBlank(width * PointsPerUnit, height * PointsPerUnit);
        added.Dictionary["Resources"] = canvas.Resources;
        added.Dictionary["Contents"] = document.AddIndirectObject(PdfStream.CreateCompressed(canvas.Content));
        if (document.PageCount == 1 && markup?.Attribute(XNamespace.Xml + "lang")?.Value is { Length: > 0 } language && language != "und")
            document.Catalog.SetString("Lang", language);
        return document.PageCount;

        XpsCanvas NewCanvas()
        {
            var fresh = new XpsCanvas(document, budget, area.Through(toPage), ContentTransform.Identity);
            fresh.Concatenate(toPage);
            return fresh;
        }
    }

    private static double Side(XElement? page, XElement content, string attribute, double otherwise)
    {
        var side = page == null ? 0 : XpsNumbers.Number(page, attribute, 0);
        if (side <= 0)
            side = XpsNumbers.Number(content, attribute, 0);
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
                navigation.AddBookmark((string?)entry.Attribute("Description") ?? "", (int)XpsNumbers.Number(entry, "OutlineLevel", 1),
                    (string?)entry.Attribute("OutlineTarget"), part, fixedDocument);
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not XpsLimitException)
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
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not XpsLimitException)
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
