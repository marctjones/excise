using System;
using System.IO;
using System.Linq;
using Excise.Core.Primitives;
using Excise.Core.Signatures;
using Excise.Formats.Pictures;

namespace Excise.App.Services;

/// <summary>A signed file holds something else than a PDF, which the user may want to save.</summary>
internal sealed class NotAPdfInsideException(byte[] content) : Exception(Strings.TheSignedFileDoesNotHold)
{
    internal byte[] Content { get; } = content;
}

/// <summary>What is inside a <c>.p7m</c> file: the PDF, or what else it is and what to call it.</summary>
internal static class SignedFileContent
{
    /// <summary>How far into a file its <c>%PDF-</c> can be.</summary>
    private const int HeaderSearch = 1024;

    /// <summary>"contract.pdf" for "contract.pdf.p7m" and for "contract.p7m".</summary>
    internal static string PdfPathFor(string signedPath)
    {
        var inner = SignedEnvelope.InnerPath(signedPath);
        return string.Equals(Path.GetExtension(inner), ".pdf", StringComparison.OrdinalIgnoreCase) ? inner : inner + ".pdf";
    }

    /// <exception cref="SignedEnvelopeException">There is no document in it that can be read.</exception>
    /// <exception cref="NotAPdfInsideException">There is one, and it is no PDF.</exception>
    internal static byte[] ReadPdf(string signedPath)
    {
        var content = SignedEnvelope.ReadContent(signedPath);
        return content.AsSpan(0, Math.Min(content.Length, HeaderSearch)).IndexOf("%PDF-"u8) >= 0
            ? content
            : throw new NotAPdfInsideException(content);
    }

    /// <summary>What the content is, to go inside a sentence, and a safe name to save it under.</summary>
    /// <remarks>The bytes decide where they can. Otherwise it is only what the signed file's name says.</remarks>
    internal static (string Kind, string FileName) Describe(string signedPath, byte[] content)
    {
        var name = AttachmentFileNames.ToSafeFileName(Path.GetFileName(SignedEnvelope.InnerPath(signedPath)), 1);
        var named = Path.GetExtension(name).ToLowerInvariant();
        var (kind, extension) = Sniff(content, named);
        if (kind == null)
            return (named.Length > 1 ? UiText.Format(Strings.AFile, UnicodeTextSafety.EscapeForDisplay(named)) : Strings.AFileOfAKindExcise, name);
        // "invoice.p7m" says nothing about what is inside; "invoice.xml.p7m" does.
        return (kind, named.Length > 1 ? name : name + extension);
    }

    private static (string? Kind, string Extension) Sniff(ReadOnlySpan<byte> content, string named)
    {
        var text = content.StartsWith("\uFEFF"u8) ? content[3..] : content;
        if (text.StartsWith("<?xml"u8))
            return (Strings.AnXMLFile, ".xml");
        if (text.StartsWith(@"{\rtf"u8))
            return (Strings.AnRTFDocument, ".rtf");
        if (text.StartsWith("Content-Type:"u8) || text.StartsWith("MIME-Version:"u8))
            return (Strings.AnEmailMessage, ".eml");
        if (content.StartsWith("PK\u0003\u0004"u8))
            return named switch
            {
                ".docx" => (Strings.AWordDocument, named),
                ".xlsx" => (Strings.AnExcelWorkbook, named),
                ".pptx" => (Strings.APowerPointPresentation, named),
                ".odt" or ".ods" or ".odp" => (Strings.AnOpenDocumentFile, named),
                _ => (Strings.AZIPArchive, ".zip"),
            };
        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
            return (Strings.APicture, ".jpg");
        if (content.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']))
            return (Strings.APicture, ".png");
        if (TiffFile.IsTiff(content))
            return (Strings.APicture, ".tif");
        return (null, "");
    }
}
