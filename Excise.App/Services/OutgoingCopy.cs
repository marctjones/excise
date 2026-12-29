using System;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Redaction;

namespace Excise.App.Services;

/// <summary>
/// The document a new file is written from (#2561): the open document itself when nothing is
/// pending, else a private, unencrypted copy with typed text drawn and marked content removed.
/// </summary>
internal sealed class OutgoingCopy : IDisposable
{
    public OutgoingCopy(
        PdfDocument original, PdfDocument document, string? sourcePath, PdfEncryptionOptions? encryption,
        RedactedCopySafetyReport? safetyReport)
    {
        Original = original;
        Document = document;
        SourcePath = sourcePath;
        Encryption = encryption;
        SafetyReport = safetyReport;
    }

    /// <summary>The open document. Its <c>/P</c> governs the operation: a private copy has none.</summary>
    public PdfDocument Original { get; }

    /// <summary>What to write.</summary>
    public PdfDocument Document { get; }

    /// <summary>The open document's file.</summary>
    public string? SourcePath { get; }

    /// <summary>The open document's own protection, to write the new file with; null when it has none.</summary>
    public PdfEncryptionOptions? Encryption { get; }

    /// <summary>What redacting the copy did; null when no mark was applied.</summary>
    public RedactedCopySafetyReport? SafetyReport { get; }

    /// <summary>
    /// The PDF to read in the background. The open document is written out here, on the UI thread, so that it is
    /// consistent; a private copy can wait for the background thread.
    /// </summary>
    public Func<byte[]> Bytes()
    {
        if (!ReferenceEquals(Document, Original))
            return Document.SaveToBytes;
        var bytes = Original.SaveToBytes();
        return () => bytes;
    }

    public void Dispose()
    {
        if (!ReferenceEquals(Document, Original))
            Document.Dispose();
    }
}
