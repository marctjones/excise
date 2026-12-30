using System.Globalization;
using Excise.Attachments;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Localization;

namespace Excise.Assembly;

/// <summary>How <see cref="PdfDocumentAssembly.Split"/> groups pages into output files.</summary>
public enum SplitDocumentMode
{
    /// <summary>Chunks of <see cref="SplitDocumentSpecification.PagesPerChunk"/> pages; the last may be smaller.</summary>
    Every,

    /// <summary>One output file per page.</summary>
    Single,

    /// <summary>A new file at each root-level bookmark destination.</summary>
    Bookmarks,

    /// <summary>A new file at each 0-based page index in <see cref="SplitDocumentSpecification.Boundaries"/>.</summary>
    Boundaries,
}

public sealed record SplitDocumentSpecification(
    SplitDocumentMode Mode,
    int PagesPerChunk = 1,
    IReadOnlyList<int>? Boundaries = null);

public sealed record MergeDocumentsResult(
    string OutputPath,
    int PageCount,
    IReadOnlyList<string> DroppedCatalogEntries,
    bool EncryptionPreserved)
{
    /// <summary>Attached files that are not in the output, because they are encrypted and no password was given (#2755).</summary>
    internal IReadOnlyList<string> AttachmentsLeftOut { get; init; } = [];
}

public sealed record SplitDocumentResult(
    IReadOnlyList<string> WrittenPaths,
    IReadOnlyList<string> DroppedCatalogEntries,
    bool EncryptionPreserved)
{
    /// <summary>The files attached to the document as a whole, which none of the parts has (#2755).</summary>
    internal IReadOnlyList<string> AttachmentsLeftOut { get; init; } = [];
}

/// <summary>
/// Merge and split to files: the one path the CLI and the app share (#1829). An encrypted source
/// saves encrypted (#1343), and every source passes the caller's /P page-assembly gate before
/// anything is written. <c>requireAssemble</c> receives the source and a phrase naming the
/// operation, and throws to refuse.
/// </summary>
public static class PdfDocumentAssembly
{
    public static MergeDocumentsResult Merge(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        Action<PdfDocument, string> requireAssemble,
        CancellationToken cancellationToken = default)
        => Merge(inputPaths, outputPath, requireAssemble, static _ => null, cancellationToken);

    /// <summary>Merge with passwords acquired by the caller for each source (#1947).
    /// The first source's password is preserved on encrypted output.</summary>
    public static MergeDocumentsResult Merge(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        Action<PdfDocument, string> requireAssemble,
        Func<string, string?> userPasswordForSource,
        CancellationToken cancellationToken = default)
        => Merge(inputPaths, outputPath, requireAssemble, userPasswordForSource, static _ => null, cancellationToken);

    /// <summary>
    /// Merge sources that may not be PDFs (#2375): <paramref name="convert"/> returns a new document
    /// for a file the caller converts, such as an image, and null for a PDF, which is opened here.
    /// A converted file has no protection of its own, so the output takes the PDFs' protection.
    /// </summary>
    internal static MergeDocumentsResult Merge(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        Action<PdfDocument, string> requireAssemble,
        Func<string, string?> userPasswordForSource,
        Func<string, PdfDocument?> convert,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userPasswordForSource);
        if (inputPaths.Count == 0)
            throw new ArgumentException("At least one input PDF is required.", nameof(inputPaths));
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();

        outputPath = Path.GetFullPath(outputPath);
        var opened = new List<PdfDocument>();
        try
        {
            var sources = new List<(PdfDocument Document, IReadOnlyList<int> PageIndices)>();
            var policies = new List<PdfEncryptionOptions?>();
            foreach (var inputPath in inputPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (convert(inputPath) is { } converted)
                {
                    opened.Add(converted);
                    sources.Add((converted, Enumerable.Range(0, converted.PageCount).ToArray()));
                    continue;
                }
                // If the output aliases a source, detach that source before the
                // final save so Windows does not retain a read handle over it.
                var password = userPasswordForSource(inputPath);
                var document = PdfDocumentLifetime.OpenInputForOutput(inputPath, outputPath, password);
                opened.Add(document);
                policies.Add(document.GetReEncryptionOptions(password, keepUnknownOwner: false));
                requireAssemble(document, $"merging pages from '{Path.GetFileName(inputPath)}'");
                sources.Add((document, Enumerable.Range(0, document.PageCount).ToArray()));
            }

            var encryption = ResolveMergeOutputEncryption(policies);
            // The attachments in /AF and /Names are copied; anything else in /Names is not.
            var droppedCatalogEntries = PdfDocumentMerger.CatalogEntriesNotConserved(opened[0])
                .Where(entry => entry != "AF" && !(entry == "Names" && HoldsOnlyAttachments(opened[0]))).ToList();
            cancellationToken.ThrowIfCancellationRequested();
            using var merged = PdfDocumentMerger.Merge(sources, out var attachmentsLeftOut);
            merged.Save(outputPath, encryption);
            return new MergeDocumentsResult(outputPath, merged.PageCount, droppedCatalogEntries, encryption != null)
            {
                AttachmentsLeftOut = attachmentsLeftOut,
            };
        }
        finally
        {
            foreach (var document in opened)
                document.Dispose();
        }
    }

    /// <param name="userPassword">The password <paramref name="source"/> was opened with; an encrypted
    /// source's fragments re-encrypt with it.</param>
    /// <param name="baseName">File-name stem: fragments are written as <c>{baseName}_{n}.pdf</c>.</param>
    public static SplitDocumentResult Split(
        PdfDocument source,
        string? userPassword,
        SplitDocumentSpecification specification,
        string outputFolder,
        string baseName,
        Action<PdfDocument, string> requireAssemble,
        CancellationToken cancellationToken = default,
        bool replaceExisting = false)
        => Split(source, source, source.GetReEncryptionOptions(userPassword), specification, outputFolder, baseName,
            requireAssemble, cancellationToken, replaceExisting);

    /// <summary>
    /// Split a private, unencrypted copy of a document (#2565): the permission gate reads
    /// <paramref name="original"/>, and the files get <paramref name="encryption"/>.
    /// </summary>
    internal static SplitDocumentResult Split(
        PdfDocument source,
        PdfDocument original,
        PdfEncryptionOptions? encryption,
        SplitDocumentSpecification specification,
        string outputFolder,
        string baseName,
        Action<PdfDocument, string> requireAssemble,
        CancellationToken cancellationToken = default,
        bool replaceExisting = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFolder);
        cancellationToken.ThrowIfCancellationRequested();
        requireAssemble(original, "splitting this document");

        outputFolder = Path.GetFullPath(outputFolder);
        var droppedCatalogEntries = PdfDocumentMerger.CatalogEntriesNotConserved(source);
        var paths = SplitPaths(source, specification, outputFolder, baseName);
        if (!replaceExisting)
        {
            foreach (var path in paths)
            {
                if (File.Exists(path))
                    throw new IOException(MessageText.Format(Messages.IsAlreadyInThisFolderSplitting, Path.GetFileName(path)));
            }
        }
        var fragments = PdfDocumentSplitter.Split(source, specification);
        try
        {
            Directory.CreateDirectory(outputFolder);
            for (var index = 0; index < fragments.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                fragments[index].Save(paths[index], encryption);
            }
        }
        finally
        {
            foreach (var fragment in fragments)
                fragment.Dispose();
        }

        return new SplitDocumentResult(paths, droppedCatalogEntries, encryption != null)
        {
            AttachmentsLeftOut = AttachmentCarryOver.NamesIn(source),
        };
    }

    private static bool HoldsOnlyAttachments(PdfDocument document) =>
        PdfAttachmentGraph.ResolveDict(document, document.Catalog.GetOptional("Names")) is { } names
        && names.Keys.All(key => key.Value == "EmbeddedFiles");

    /// <summary>The files a split writes, in order, so a caller can ask before it replaces any (#2617).</summary>
    internal static IReadOnlyList<string> SplitPaths(
        PdfDocument source, SplitDocumentSpecification specification, string outputFolder, string baseName)
    {
        var count = PdfDocumentSplitter.PageGroups(source, specification).Count;
        var digits = count.ToString(CultureInfo.InvariantCulture).Length;
        return Enumerable.Range(1, count)
            .Select(n => Path.Combine(outputFolder,
                $"{baseName}_{n.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0')}.pdf"))
            .ToArray();
    }

    private static PdfEncryptionOptions? ResolveMergeOutputEncryption(IReadOnlyList<PdfEncryptionOptions?> policies)
    {
        var first = policies.Count == 0 ? null : policies[0];
        foreach (var policy in policies.Skip(1))
        {
            if (!Equivalent(first, policy))
            {
                throw new InvalidOperationException(
                    "Cannot merge inputs with conflicting encryption policies. " +
                    "Use `excise decrypt` to make the output policy explicit before merging.");
            }
        }

        return first;
    }

    private static bool Equivalent(PdfEncryptionOptions? left, PdfEncryptionOptions? right)
        => left is null || right is null
            ? left is null && right is null
            : left.Algorithm == right.Algorithm
              && left.Permissions == right.Permissions
              && left.EncryptMetadata == right.EncryptMetadata;
}
