using Excise.App.Services.Host;

namespace Excise.App.Services;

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
        new(Strings.AllSupportedFiles, [.. PagesFromFiles.Patterns, "*" + Excise.Signatures.SignedEnvelope.Extension, "*.fdf", "*.xfdf"]);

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
