using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using Excise.Core.Document;
using Excise.Core.Writing;
using Excise.Objects.Primitives;

namespace Excise.Formats.DjVu;

/// <summary>
/// DjVu files as PDF pages (#2766), with the hidden text, bookmarks, links and page labels.
/// </summary>
internal static class DjVuPages
{
    public static IReadOnlyList<string> Extensions { get; } = [".djvu", ".djv"];

    /// <summary>Pages converted at once. Each holds its pictures in memory.</summary>
    private static readonly int Workers = Math.Clamp(Environment.ProcessorCount, 1, 8);

    /// <summary>How many pages <see cref="ToDocument"/> makes, without decoding them.</summary>
    public static int CountPages(string path) => Read(path, file => file.Pages.Count);

    /// <summary>
    /// The file as a document to read at once: a new PDF at <paramref name="pdfPath"/>, which gets its pages in the
    /// background, or when one is needed. The first is there.
    /// </summary>
    /// <remarks>A later page that is damaged is empty, and <see cref="PdfFileInParts.Failures"/> says so.</remarks>
    /// <exception cref="InvalidDataException">The file is not a DjVu file, is too large, or its first page is damaged.</exception>
    public static PdfDocument Open(string path, string pdfPath) =>
        Read(path, file =>
        {
            // Drawing the page on screen needs a processor too.
            var document = Start(file, pdfPath, Math.Max(1, Workers - 1));
            if (document.Parts!.Failures is [{ Part: 0, Reason: var reason }, ..])
            {
                document.Dispose();
                ExceptionDispatchInfo.Throw(reason);
            }
            return document;
        });

    /// <summary>The whole file as a document, which reads the new PDF at <paramref name="pdfPath"/> for as long as it is open.</summary>
    /// <exception cref="InvalidDataException">The file is not a DjVu file, is damaged or is too large.</exception>
    public static PdfDocument ToDocument(string path, string pdfPath, CancellationToken cancellation) =>
        Read(path, file =>
        {
            // Waiting for pages that are already done doesn't look at the stop.
            cancellation.ThrowIfCancellationRequested();
            var document = Start(file, pdfPath, Workers);
            try
            {
                document.Parts!.Whole.WaitAsync(cancellation).GetAwaiter().GetResult();
                if (document.Parts.Failures is [{ Reason: var reason }, ..])
                    ExceptionDispatchInfo.Throw(reason);
                return document;
            }
            catch
            {
                document.Dispose();
                throw;
            }
        });

    private static T Read<T>(string path, Func<DjVuDocument, T> read)
    {
        try
        {
            return read(DjVuDocument.Open(File.ReadAllBytes(path), name => ReadBeside(path, name)));
        }
        catch (DjVuFormatException ex)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} can't be opened. {ex.Message}", ex);
        }
    }

    /// <summary>Another file of a document that is spread over several: only one in the same folder.</summary>
    private static byte[]? ReadBeside(string path, string name)
    {
        if (name.Length == 0 || name.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
            return null;
        var file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, name);
        return File.Exists(file) ? File.ReadAllBytes(file) : null;
    }

    private static PdfDocument Start(DjVuDocument file, string pdfPath, int workers)
    {
        using var document = PdfDocument.CreateNew();
        var font = new HiddenTextFont(document);
        var numbers = new (int First, int Count)[file.Pages.Count];
        var kids = new PdfArray();
        var parent = document.Catalog.GetReference("Pages");
        var pages = file.Pages.Select(page => DjVuPageLayers.Page(page.Info, parent)).ToList();
        foreach (var page in pages)
            kids.Add(document.AddIndirectObject(page));

        // All at once: adding pages one at a time reads the page tree again for each.
        var tree = (PdfDictionary)document.Resolve(parent);
        tree["Kids"] = kids;
        tree.SetInt("Count", kids.Count);
        // A save leaves out what nothing names, and the pages that will use the font come later.
        tree["Resources"] = new PdfDictionary { ["Font"] = new PdfDictionary { [HiddenTextFont.Name] = font.Reference } };
        AddLinks(document, file, pages, kids);
        AddBookmarks(document, file, file.Bookmarks, null);
        AddLabels(document, file);

        var next = document.NextFreeObjectNumber;
        for (var i = 0; i < numbers.Length; i++)
        {
            numbers[i] = (next, DjVuPageLayers.MostObjects(file.Pages[i]));
            DjVuPageLayers.Connect(pages[i], next);
            next += numbers[i].Count;
        }
        return PdfFileInParts.Open(pdfPath, document, numbers, 
            part => Convert(file.Pages[part], part).ToObjects(numbers[part].First, font), workers);
    }

    private static DjVuPageLayers Convert(DjVuPage page, int index)
    {
        try
        {
            return DjVuPageLayers.Read(page);
        }
        catch (DjVuFormatException ex)
        {
            throw new DjVuFormatException($"Page {index + 1}: {ex.Message}");
        }
    }

    private static void AddLinks(
        PdfDocument document, DjVuDocument file, List<PdfDictionary> pages, PdfArray references)
    {
        for (var i = 0; i < pages.Count; i++)
        {
            var annotations = new PdfArray();
            foreach (var link in LinksOf(file.Pages[i]))
            {
                var annotation = new PdfDictionary();
                if (file.FindPage(link.Url, i) is { } target)
                    annotation["Dest"] = new PdfArray(references[target], new PdfName("Fit"));
                else if (WebAction(link.Url) is { } action)
                    annotation["A"] = action;
                else
                    continue;
                annotation.SetName("Type", "Annot");
                annotation.SetName("Subtype", "Link");
                annotation["Border"] = new PdfArray(new PdfInteger(0), new PdfInteger(0), new PdfInteger(0));
                annotation["Rect"] = DjVuPageLayers.AreaOf(link, file.Pages[i].Info);
                if (link.Comment.Length > 0)
                    annotation.SetString("Contents", link.Comment);
                annotations.Add(document.AddIndirectObject(annotation));
            }
            if (annotations.Count > 0)
                pages[i]["Annots"] = annotations;
        }
    }

    /// <summary>A page's links, or none when they are damaged: the page can be read without them.</summary>
    private static IReadOnlyList<DjVuLink> LinksOf(DjVuPage page)
    {
        try
        {
            return page.ReadLinks();
        }
        catch (DjVuFormatException)
        {
            return [];
        }
    }

    private static void AddBookmarks(
        PdfDocument document, DjVuDocument file, IReadOnlyList<DjVuBookmark> bookmarks, PdfReference? parent)
    {
        foreach (var bookmark in bookmarks)
        {
            var page = file.FindPage(bookmark.Url);
            var reference = parent is { } above
                ? document.AddChildOutlineItem(above, bookmark.Title, (page ?? 0) + 1)
                : document.AddOutlineItem(bookmark.Title, (page ?? 0) + 1);
            if (page == null && document.Resolve(reference) is PdfDictionary item)
            {
                item.Remove("Dest");
                if (WebAction(bookmark.Url) is { } action)
                    item["A"] = action;
            }
            AddBookmarks(document, file, bookmark.Children, reference);
        }
    }

    /// <summary>Opens a web address. Null for one that is not complete, such as a page of another DjVu file.</summary>
    private static PdfDictionary? WebAction(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.IsFile)
            return null;
        var action = new PdfDictionary();
        action.SetName("S", "URI");
        action.SetString("URI", uri.AbsoluteUri);
        return action;
    }

    /// <summary>The labels the file gives its pages. Without any, pages just count.</summary>
    private static void AddLabels(PdfDocument document, DjVuDocument file)
    {
        if (file.Pages.All(page => page.Title == page.Id))
            return;
        var numbers = new PdfArray();
        for (var i = 0; i < file.Pages.Count; i++)
        {
            var page = file.Pages[i];
            var label = new PdfDictionary();
            if (page.Title != page.Id)
            {
                label.SetString("P", page.Title);
            }
            else
            {
                label.SetName("S", "D");
                label.SetInt("St", i + 1);
            }
            numbers.Add(i);
            numbers.Add(label);
        }
        var labels = new PdfDictionary();
        labels["Nums"] = numbers;
        document.Catalog["PageLabels"] = labels;
    }
}
