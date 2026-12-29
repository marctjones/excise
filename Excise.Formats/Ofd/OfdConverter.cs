using System.Globalization;
using System.Xml.Linq;
using Excise.Core;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Formats.Shared;

namespace Excise.Formats.Ofd;

/// <summary>
/// Makes a PDF document of an OFD one: a page for each page, with its text, annotations, seals, links and
/// bookmarks. See README.md for the sources and for what is left out.
/// </summary>
internal sealed class OfdConverter
{
    /// <summary>OFD counts in millimetres from the top left, and PDF in 1/72 inch from the bottom left.</summary>
    private const double PointsPerUnit = 72 / 25.4;

    private readonly OfdPackage _package;
    private readonly PackageLimits _limits;
    private readonly List<OfdDocument> _documents;

    private OfdConverter(OfdPackage package, PackageLimits limits)
    {
        (_package, _limits) = (package, limits);
        _documents = OfdDocument.ReadAll(package);
        var pages = _documents.Sum(d => d.Pages.Count);
        if (pages == 0)
            throw new InvalidDataException("The document has no pages.");
        if (pages > limits.Pages)
            throw new PackageLimitException("it has too many pages");
    }

    /// <summary>The pages of the file as a new PDF document.</summary>
    /// <param name="path">The .ofd file.</param>
    /// <param name="readPicture">Decodes the pictures in it.</param>
    /// <param name="cancellation">Stops the work between elements.</param>
    /// <param name="limits">Other limits than the usual ones, for tests.</param>
    /// <exception cref="InvalidDataException">
    /// It is not an OFD document, or an encrypted, damaged or oversized one. The message is for the user.
    /// </exception>
    public static PdfDocument ToDocument(
        string path, PackagePictureReader readPicture, CancellationToken cancellation = default, PackageLimits? limits = null) =>
        Run(path, limits ?? PackageLimits.Default, converter => converter.Convert(readPicture, cancellation));

    /// <summary>How many pages <see cref="ToDocument"/> makes, without drawing them.</summary>
    /// <exception cref="InvalidDataException">As for <see cref="ToDocument"/>.</exception>
    public static int CountPages(string path) => Run(path, PackageLimits.Default, converter => converter._documents.Sum(d => d.Pages.Count));

    /// <summary>How many electronic signatures and seals the file holds. None of them is checked.</summary>
    /// <exception cref="InvalidDataException">As for <see cref="ToDocument"/>.</exception>
    public static int CountSignatures(string path) => Run(path, PackageLimits.Default, converter => converter._documents.Sum(d => d.Signatures().Count));

    private static T Run<T>(string path, PackageLimits limits, Func<OfdConverter, T> work)
    {
        var name = Path.GetFileName(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            using var package = new OfdPackage(file, limits);
            if (package.IsEncrypted)
                throw new EncryptedException();
            return work(new OfdConverter(package, limits));
        }
        catch (EncryptedException ex)
        {
            throw new InvalidDataException($"{name} is encrypted, and Excise can't open encrypted OFD documents.", ex);
        }
        catch (PackageLimitException ex)
        {
            throw new InvalidDataException($"{name} is too large or complex: {ex.Message}.", ex);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            throw new InvalidDataException($"{name} is damaged or isn't an OFD document Excise can read.", ex);
        }
    }

    private sealed class EncryptedException : Exception;

    // ── Pages ───────────────────────────────────────────────────────────────

    private PdfDocument Convert(PackagePictureReader readPicture, CancellationToken cancellation)
    {
        var document = PdfDocument.CreateNew();
        try
        {
            var budget = new DrawingBudget(_limits, cancellation);
            var outline = new List<OfdNavigation.Entry>();
            foreach (var source in _documents)
            {
                var painter = new OfdPainter(document, _package, budget, readPicture);
                var seals = new OfdSeals(document, _package, budget, _limits, readPicture);
                var navigation = new OfdNavigation(document, budget);
                var stamps = source.Signatures().SelectMany(source.Stamps).ToLookup(s => s.PageId);
                var annotations = Annotations(source);
                foreach (var page in source.Pages)
                {
                    budget.StartPage();
                    painter.Links.Clear();
                    var toPage = AddPage(document, source, page, painter, seals, budget, page.Id == null ? [] : stamps[page.Id], page.Id == null ? [] : annotations[page.Id]);
                    navigation.AddPage(page.Id, document.PageCount, toPage, painter.Links);
                }
                painter.Finish();
                budget.StartPage();
                navigation.Finish(source, outline);
                AddAttachments(document, source);
            }
            OfdNavigation.WriteOutline(document, outline);
            ReadProperties(document, _documents[0].Body.Child("DocInfo"));
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>From a page's millimetres, with the corner of its area anywhere, to PDF page coordinates.</summary>
    internal static ContentTransform ToPage(PageBounds area) =>
        new(PointsPerUnit, 0, 0, -PointsPerUnit, -area.Left * PointsPerUnit, area.Bottom * PointsPerUnit);

    private static ContentTransform AddPage(PdfDocument document, OfdDocument source, OfdPage page, OfdPainter painter, OfdSeals seals, DrawingBudget budget,
        IEnumerable<OfdStamp> stamps, IEnumerable<string> annotations)
    {
        OfdDocument.Sheet? sheet = null;
        try
        {
            sheet = page.Part == null ? null : source.ReadPage(page.Part);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
        {
            // Told on the page.
        }

        var area = source.AreaOfPage(sheet?.Root);
        var toPage = ToPage(area);
        var bounds = area.Through(toPage);
        var canvas = NewCanvas();
        var isWhole = false;
        if (sheet != null)
        {
            try
            {
                DrawSheet(source, sheet, painter, canvas, toPage);
                foreach (var part in annotations)
                    DrawAnnotations(source.ReadPage(part), painter, canvas, toPage);
                isWhole = true;
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
            {
                // Half a page could pass for a whole one, so it starts again with the message.
                canvas = NewCanvas();
                painter.Links.Clear();
            }
        }
        if (!isWhole)
            painter.Note(canvas, bounds, "This page is damaged, and Excise can't show it.");
        foreach (var stamp in isWhole ? stamps : [])
        {
            if (!seals.Draw(source, stamp, canvas, toPage))
                painter.Note(canvas, stamp.Box.Through(toPage), "This seal can't be shown.");
        }

        var added = document.Pages.AddBlank(bounds.Width, bounds.Height);
        added.Dictionary["Resources"] = canvas.Resources;
        added.Dictionary["Contents"] = document.AddIndirectObject(PdfStream.CreateCompressed(canvas.Content));
        return toPage;

        ContentCanvas NewCanvas() => new(document, budget, bounds, ContentTransform.Identity);
    }

    /// <summary>Draw a page and its templates: background, body and foreground, the template first in each.</summary>
    internal static void DrawSheet(OfdDocument source, OfdDocument.Sheet sheet, OfdPainter painter, ContentCanvas canvas, ContentTransform toPage)
    {
        var layers = new List<(int Order, IEnumerable<XElement> Elements, OfdResources Resources)>();
        foreach (var (template, order) in source.Templates(sheet.Root))
            layers.Add((order * 2, template.Root.Children("Content").SelectMany(c => c.Elements()), template.Resources));
        foreach (var content in sheet.Root.Children("Content"))
        {
            // Objects that stand in no layer are drawn with the body.
            foreach (var element in content.Elements())
                layers.Add((OfdDocument.Order(element.Name.LocalName == "Layer" ? element.Text("Type") : null, 1) * 2 + 1, [element], sheet.Resources));
        }
        foreach (var (_, elements, resources) in layers.OrderBy(l => l.Order))
            painter.Draw(elements, canvas, new OfdPainter.Frame(toPage, toPage, null, resources));
    }

    // ── Annotations ─────────────────────────────────────────────────────────

    /// <summary>The files with the annotations of each page, by the page's number.</summary>
    private ILookup<string, string> Annotations(OfdDocument source)
    {
        var files = new List<(string Page, string Part)>();
        if (source.ReadOptional("Annotations") is var (root, part))
        {
            foreach (var page in root.Children("Page"))
            {
                if (page.Text("PageID") is { } id && _package.Find(part, page.ChildText("FileLoc"), source.Folder) is { } file)
                    files.Add((id, file));
            }
        }
        return files.ToLookup(f => f.Page, f => f.Part);
    }

    /// <summary>Annotations become part of the page, looking as they do in the file.</summary>
    private static void DrawAnnotations(OfdDocument.Sheet sheet, OfdPainter painter, ContentCanvas canvas, ContentTransform toPage)
    {
        foreach (var annotation in sheet.Root.Children("Annot").Where(a => a.Flag("Visible", true)))
        {
            foreach (var appearance in annotation.Children("Appearance"))
                painter.DrawAppearance(appearance, canvas, new OfdPainter.Frame(toPage, toPage, null, sheet.Resources));
        }
    }

    // ── The rest ────────────────────────────────────────────────────────────

    /// <summary>Take over the attached files that a reader would list. The others are for programs.</summary>
    private void AddAttachments(PdfDocument document, OfdDocument source)
    {
        if (source.ReadOptional("Attachments") is not var (root, list))
            return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var attachment in root.Children("Attachment").Where(a => a.Flag("Visible", true)))
        {
            if (_package.Find(list, attachment.ChildText("FileLoc"), source.Folder) is not { } part)
                continue;
            var file = part[(part.LastIndexOf('/') + 1)..];
            var name = attachment.Text("Name") ?? file;
            if (!Path.HasExtension(name))
                name += Path.GetExtension(file);
            name = string.Concat(name.Select(c => char.IsControl(c) || c is '/' or '\\' ? '_' : c));
            // The PDF finds a file by its name.
            for (var (original, i) = (name, 2); !names.Add(name); i++)
                name = $"{Path.GetFileNameWithoutExtension(original)} ({i}){Path.GetExtension(original)}";
            try
            {
                document.AddEmbeddedFile(name, _package.Read(part));
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
            {
                // The pages are worth showing without it.
            }
        }
    }

    private static void ReadProperties(PdfDocument document, XElement? information)
    {
        if (information.ChildText("Title") is { } title)
            document.SetTitle(title);
        if (information.ChildText("Author") is { } author)
            document.SetAuthor(author);
        if (information.ChildText("Subject") is { } subject)
            document.SetSubject(subject);
        var keywords = string.Join(", ", information.Child("Keywords").Children("Keyword").Select(k => k.Value.Trim()).Where(k => k.Length > 0));
        if (keywords.Length > 0)
            document.SetKeywords(keywords);
        SetDate("CreationDate", information.ChildText("CreationDate"));
        SetDate("ModDate", information.ChildText("ModDate"));

        void SetDate(string key, string? value)
        {
            if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
                document.Info?.SetString(key, date.UtcDateTime.ToString("'D:'yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture));
        }
    }
}
