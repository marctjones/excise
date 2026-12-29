using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Excise.App.Services.Host;

/// <summary>
/// One file type offered by a picker. <paramref name="MimeTypes"/> is carried
/// because the redacted-copy save dialog sets it and dropping it would change
/// what the OS panel accepts.
/// </summary>
internal sealed record FilePickerFilter(
    string Name,
    IReadOnlyList<string> Patterns,
    IReadOnlyList<string>? MimeTypes = null);

/// <summary>
/// The file types the app offers, in one place, so two call sites cannot
/// drift into offering different patterns for the same thing.
/// </summary>
internal static class FilePickerFilters
{
    internal static FilePickerFilter Pdf { get; } =
        new(Strings.PDFFiles, new[] { "*.pdf" });

    /// <summary>
    /// The redacted-copy save dialog's filter: a different display name and an
    /// explicit MIME type, both preserved verbatim from the pre-#1500 dialog.
    /// </summary>
    internal static FilePickerFilter PdfDocumentWithMimeType { get; } =
        new(Strings.PDFDocument, new[] { "*.pdf" }, new[] { "application/pdf" });

    internal static FilePickerFilter Png { get; } =
        new(Strings.PNGImage, new[] { "*.png" });

    internal static FilePickerFilter Jpeg { get; } =
        new(Strings.JPEGImage, new[] { "*.jpg", "*.jpeg" });

    /// <summary>Files that open as pages: a PDF, an image (#2375), or another kind in <see cref="PageFiles"/>.</summary>
    internal static FilePickerFilter PagesFromFiles { get; } =
        new(Strings.DocumentsAndImages, ["*.pdf", .. PageFiles.Extensions.Select(e => "*" + e)]);

    /// <summary>What File &gt; Open takes: those, signed files with one of them inside, and comments or form data that open with their PDF.</summary>
    internal static FilePickerFilter Openable { get; } =
        new(Strings.AllSupportedFiles, [.. PagesFromFiles.Patterns, "*" + Excise.Core.Signatures.SignedEnvelope.Extension, "*.fdf", "*.xfdf"]);

    /// <summary>Comments or form data without their PDF.</summary>
    internal static FilePickerFilter FormsData { get; } =
        new(Strings.FDFAndXFDFFiles, new[] { "*.fdf", "*.xfdf" });

    internal static FilePickerFilter Fdf { get; } =
        new("FDF", new[] { "*.fdf" });

    internal static FilePickerFilter Xfdf { get; } =
        new("XFDF", new[] { "*.xfdf" });

    internal static FilePickerFilter Images { get; } =
        new(Strings.Images, new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp" });

    internal static FilePickerFilter Pkcs12Certificate { get; } =
        new(Strings.PKCS12Certificate, new[] { "*.p12", "*.pfx" });

    /// <summary>A certificate without its private key, to give to others.</summary>
    internal static FilePickerFilter PublicCertificate { get; } =
        new(Strings.Certificate, new[] { "*.cer", "*.crt", "*.pem", "*.der" });
}

/// <summary>Request for the "open file(s)" picker.</summary>
internal sealed record OpenFilesRequest
{
    public required string Title { get; init; }

    public bool AllowMultiple { get; init; }

    /// <summary>Empty means an unfiltered picker.</summary>
    public IReadOnlyList<FilePickerFilter> Filters { get; init; } = Array.Empty<FilePickerFilter>();
}

/// <summary>Request for the "save file as" picker.</summary>
internal sealed record SaveFileRequest
{
    public required string Title { get; init; }

    /// <summary>
    /// Null means "do not force an extension". Load-bearing for attachments: an
    /// embedded file is arbitrary content, and renaming a ZUGFeRD invoice to
    /// <c>.pdf</c> on the way out would be a corruption we invented.
    /// </summary>
    public string? DefaultExtension { get; init; }

    public string? SuggestedFileName { get; init; }

    /// <summary>Empty means an unfiltered picker.</summary>
    public IReadOnlyList<FilePickerFilter> Filters { get; init; } = Array.Empty<FilePickerFilter>();

    /// <summary>
    /// Where the panel opens. Best effort: a directory that does not exist, or
    /// a platform that cannot honour it, is ignored rather than failing the
    /// pick.
    /// </summary>
    public string? SuggestedStartDirectory { get; init; }

    /// <summary>
    /// The file becomes the open document. Where documents have no paths, that is the only save
    /// that reaches the place the user picked (#2679).
    /// </summary>
    public bool IsSaveAs { get; init; }

    /// <summary>
    /// The caller writes the file and then calls <see cref="IFilePicker.DeliverAsync"/>, or
    /// <see cref="IFilePicker.AbandonAsync"/>. Any other save but Save As is refused where documents have no paths (#2933).
    /// </summary>
    public bool IsDelivered { get; init; }
}

/// <summary>
/// File and folder pickers as a dependency (#1500 step 1), so a view model
/// neither builds Avalonia <c>FilePicker*Options</c> nor resolves a storage
/// provider of its own.
/// </summary>
/// <remarks>
/// Every method returns local filesystem paths, never Avalonia storage items:
/// a cancelled or unavailable picker yields an empty list / null, which is
/// exactly what the pre-#1500 call sites produced.
/// </remarks>
internal interface IFilePicker
{
    /// <summary>The chosen local paths; empty if cancelled or unavailable.</summary>
    Task<IReadOnlyList<string>> OpenFilesAsync(OpenFilesRequest request);

    /// <summary>The chosen local path; null if cancelled or unavailable.</summary>
    Task<string?> SaveFileAsync(SaveFileRequest request);

    /// <summary>The chosen folder's local path; null if cancelled or unavailable.</summary>
    Task<string?> PickFolderAsync(string title);

    /// <summary>
    /// The new file is written at <paramref name="path"/>, which <see cref="SaveFileAsync"/> gave. Where documents
    /// have no paths, this puts it where the user wants it, and that may fail.
    /// </summary>
    Task DeliverAsync(string path) => Task.CompletedTask;

    /// <summary>There will be no file at <paramref name="path"/>, which <see cref="SaveFileAsync"/> gave.</summary>
    Task AbandonAsync(string path) => Task.CompletedTask;
}
