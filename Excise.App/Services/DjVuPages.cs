using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.DjVu;

namespace Excise.App.Services;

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

    /// <exception cref="InvalidDataException">The file is not a DjVu file, is damaged or is too large.</exception>
    public static PdfDocument ToDocument(string path, CancellationToken cancellation) =>
        Read(path, file =>
        {
            var document = PdfDocument.CreateNew();
            try
            {
                Fill(document, file, cancellation);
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

    private static void Fill(PdfDocument document, DjVuDocument file, CancellationToken cancellation)
    {
        var text = new HiddenTextFont(document);
        var kids = new PdfArray();
        var pages = new List<PdfDictionary>();
        // A range of its own per worker would put whole parts of a book in memory: hand pages out one by one, in order.
        var converted = file.Pages.Select((page, index) => (page, index))
            .AsParallel().AsOrdered().WithDegreeOfParallelism(Workers).WithMergeOptions(ParallelMergeOptions.NotBuffered)
            .WithCancellation(cancellation)
            .Select(item => Convert(item.page, item.index));
        try
        {
            foreach (var layers in converted)
            {
                var page = layers.ToPage(document, text);
                page["Parent"] = document.Catalog.GetReference("Pages");
                pages.Add(page);
                kids.Add(document.AddIndirectObject(page));
            }
        }
        catch (AggregateException ex) when (ex.InnerExceptions.OfType<DjVuFormatException>().FirstOrDefault() is { } damaged)
        {
            throw new DjVuFormatException(damaged.Message);
        }

        // All at once: adding pages one at a time reads the page tree again for each.
        var tree = (PdfDictionary)document.Resolve(document.Catalog.GetReference("Pages"));
        tree["Kids"] = kids;
        tree.SetInt("Count", kids.Count);
        text.Finish();
        AddLinks(document, file, pages, kids, cancellation);
        AddBookmarks(document, file, file.Bookmarks, null);
        AddLabels(document, file);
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
        PdfDocument document, DjVuDocument file, List<PdfDictionary> pages, PdfArray references, CancellationToken cancellation)
    {
        for (var i = 0; i < pages.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var annotations = new PdfArray();
            foreach (var link in file.Pages[i].ReadLinks())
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
