using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Operations;
using Excise.Core.Writing;
using Excise.Rendering;
using SkiaSharp;

namespace Excise.RenderTools;

/// <summary>One file a route wrote.</summary>
/// <param name="Pages">For copied pages: which page of the original became which page here, from 0. Null when the whole file is compared.</param>
internal sealed record WrittenFile(string Path, string? Password = null, IReadOnlyList<(int Before, int After)>? Pages = null);

/// <summary>One way Excise writes a file, and what that way is meant to change.</summary>
/// <param name="Name">What the person would call it.</param>
/// <param name="Write">Opens the original from its bytes, writes into the directory, and says what it wrote.</param>
/// <param name="PagesDrawnDifferently">Pages of the original, from 0, that are meant to look different.</param>
internal sealed record SaveRoute(
    string Name, Func<byte[], string?, string, IEnumerable<WrittenFile>> Write, SaveRules Rules, params int[] PagesDrawnDifferently)
{
    public override string ToString() => Name;
}

/// <summary>The ways Excise writes a file that do not need to know what is in it.</summary>
internal static class SaveRoutes
{
    private const string Password = "save-losses";

    private static readonly SaveRules DecodedWithoutPrivateData = new(
        (_, path) => path.EndsWith("/Thumb", StringComparison.Ordinal) || path.EndsWith("/PieceInfo", StringComparison.Ordinal),
        CompareDecoded: true);

    /// <summary>Opened and saved, with nothing changed.</summary>
    public static SaveRoute Save { get; } = Whole("save", (document, path) => document.Save(path));

    /// <summary>Taking pages into a new file.</summary>
    public static SaveRoute Extract { get; } = new("extract pages", (source, password, directory) =>
    {
        using var document = Open(source, password);
        // Last page first, so that a page taken by its position shows.
        var order = Enumerable.Range(0, document.PageCount).Reverse().ToList();
        using var copy = PdfDocumentSplitter.ExtractPages(document, order);
        return [Written(copy, directory, order.Select((page, i) => (page, i)))];
    }, SaveRules.Exact);

    /// <summary>Reduce File Size, without making pictures smaller.</summary>
    public static SaveRoute Reduce { get; } = new("reduce size", (source, password, directory) =>
    {
        using var document = Open(source, password);
        var path = NewPath(directory);
        PdfDocumentOptimizer.SaveOptimizedCopy(
            document.SaveToBytes(), path, PdfOptimizationOptions.ForPreset(PdfOptimizationPreset.Lossless));
        return [new WrittenFile(path)];
    }, DecodedWithoutPrivateData);

    public static IReadOnlyList<SaveRoute> All { get; } =
    [
        Save,
        Whole("save after reading and drawing every page", (document, path) =>
        {
            var renderer = new SkiaRenderer();
            foreach (var page in document.GetPages())
            {
                _ = page.Text;
                _ = page.GetAnnotations();
                renderer.RenderPage(page, new RenderOptions { Dpi = 36, BackgroundColor = SKColors.White }).Dispose();
            }
            document.Save(path);
        }),
        new("save three times", (source, password, directory) =>
        {
            for (var i = 0; i < 2; i++)
            {
                using var document = Open(source, password);
                source = document.SaveToBytes();
                password = null;
            }
            using var last = Open(source, password);
            return [Written(last, directory)];
        }, SaveRules.Exact),
        Encrypted("encrypt, AES-256", PdfEncryptionAlgorithm.Aes256),
        Encrypted("encrypt, AES-128", PdfEncryptionAlgorithm.Aes128),
        new("encrypt, open again and remove the protection", (source, password, directory) =>
        {
            byte[] encrypted;
            using (var document = Open(source, password))
                encrypted = document.SaveToBytes(new PdfEncryptionOptions { UserPassword = Password });
            using var opened = Open(encrypted, Password);
            return [Written(opened, directory)];
        }, SaveRules.Exact),
        Whole("add a note and a highlight", (document, path) =>
        {
            document.AddTextAnnotation(1, new PdfRectangle(5, 5, 9, 9), "a note");
            document.AddHighlightAnnotation(1, new PdfRectangle(10, 5, 20, 9));
            document.Save(path);
        }, (change, path) => change == SaveChange.Added && path.Contains("/Kids[0]/Annots", StringComparison.Ordinal), 0),
        Whole("turn a page", (document, path) =>
        {
            document.GetPage(1).Rotation = 90;
            document.Save(path);
        }, (_, path) => path.EndsWith("/Kids[0]/Rotate", StringComparison.Ordinal), 0),
        new("move and delete a page", (source, password, directory) =>
        {
            using var document = Open(source, password);
            var count = document.PageCount;
            document.Pages.Move(0, count - 1);
            document.Pages.RemoveAt(0);
            // Page 1 went last and page 2 is gone.
            return [Written(document, directory,
                Enumerable.Range(2, count - 2).Select(page => (page, page - 2)).Append((0, count - 2)))];
        }, SaveRules.Exact),
        Reduce,
        Extract,
        new("split into single pages", (source, password, directory) =>
        {
            using var document = Open(source, password);
            var files = new List<WrittenFile>();
            var parts = PdfDocumentSplitter.SplitToSinglePages(document);
            for (var i = 0; i < parts.Count; i++)
            {
                using var part = parts[i];
                files.Add(Written(part, directory, [(i, 0)]));
            }
            return files;
        }, SaveRules.Exact),
        new("combine", (source, password, directory) =>
        {
            using var document = Open(source, password);
            using var other = OtherDocument();
            var pages = Enumerable.Range(0, document.PageCount).ToList();
            using var first = PdfDocumentMerger.Merge([(document, pages), (other, [0])]);
            using var second = PdfDocumentMerger.Merge([(other, [0]), (document, pages)]);
            return
            [
                Written(first, directory, pages.Select(page => (page, page))),
                Written(second, directory, pages.Select(page => (page, page + 1))),
            ];
        }, SaveRules.Exact),
        new("insert into another file", (source, password, directory) =>
        {
            using var document = Open(source, password);
            using var other = OtherDocument();
            for (var i = 0; i < document.PageCount; i++)
                other.Pages.Insert(i, document.GetPage(i + 1));
            return [Written(other, directory, Enumerable.Range(0, document.PageCount).Select(page => (page, page)))];
        }, SaveRules.Exact),
    ];

    public static PdfDocument Open(byte[] source, string? password = null) =>
        PdfDocument.Open(source, new PdfOpenOptions { UserPassword = password });

    /// <summary>A route that changes the open document and saves it.</summary>
    public static SaveRoute Whole(
        string name, Action<PdfDocument, string> write, Func<SaveChange, string, bool>? expected = null, params int[] pagesDrawnDifferently) =>
        new(name, (source, password, directory) =>
        {
            using var document = Open(source, password);
            var path = NewPath(directory);
            write(document, path);
            return [new WrittenFile(path)];
        }, new SaveRules(expected), pagesDrawnDifferently);

    /// <summary>Write the original by one route and list what the files lost or changed.</summary>
    public static List<SaveDifference> Run(SaveRoute route, string original, string? password, string directory, Action<WrittenFile>? alsoCheck = null)
    {
        var written = route.Write(File.ReadAllBytes(original), password, directory);
        var differences = new List<SaveDifference>();
        using var before = QpdfObjects.Load(original, password, route.Rules.CompareDecoded);
        foreach (var file in written)
        {
            using (var after = QpdfObjects.Load(file.Path, file.Password, route.Rules.CompareDecoded))
            {
                differences.AddRange(file.Pages is { } pages
                    ? SavedFileComparison.CopiedPages(before, after, pages, route.Rules)
                    : SavedFileComparison.WholeFile(before, after, route.Rules));
            }
            alsoCheck?.Invoke(file);
            File.Delete(file.Path);
        }
        return differences;
    }

    private static SaveRoute Encrypted(string name, PdfEncryptionAlgorithm algorithm) => new(name, (source, password, directory) =>
    {
        using var document = Open(source, password);
        var path = NewPath(directory);
        document.Save(path, new PdfEncryptionOptions { UserPassword = Password, Algorithm = algorithm });
        return [new WrittenFile(path, Password)];
    }, SaveRules.Exact);

    private static PdfDocument OtherDocument()
    {
        using var blank = PdfDocument.CreateNew();
        blank.Pages.AddBlank(200, 200);
        return PdfDocument.Open(blank.SaveToBytes());
    }

    private static WrittenFile Written(PdfDocument document, string directory, IEnumerable<(int, int)>? pages = null)
    {
        var path = NewPath(directory);
        document.Save(path);
        return new WrittenFile(path, null, pages?.ToList());
    }

    private static string NewPath(string directory) => Path.Combine(directory, Guid.NewGuid().ToString("N") + ".pdf");
}
