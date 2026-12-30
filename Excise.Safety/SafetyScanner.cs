using System.Text;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;

namespace Excise.Safety;

/// <summary>How much of a file to look at.</summary>
internal enum SafetyScanDepth
{
    /// <summary>What the file asks a reader to do, its attachments, and its two ends. Little is unpacked.</summary>
    Actions,

    /// <summary>Every object as well: data that doesn't unpack or never ends, and content in other files.</summary>
    WholeFile,
}

/// <summary>
/// Looks for signs of attack and damage in a PDF. It runs nothing, contacts nothing and changes nothing.
/// </summary>
/// <remarks>
/// It is no virus scanner: an attack it doesn't know looks like an ordinary file, so no result means "safe".
/// It must not cry wolf either. What ordinary files have too, such as the scripts of a form or a link to a file on
/// the office's server, is at most a note.
/// </remarks>
internal static class SafetyScanner
{
    /// <summary>Form data is searched this far.</summary>
    private const int MaxFormBytes = 32 * 1024 * 1024;

    /// <summary>
    /// Checks one file. A file that cannot be opened gives a report that says why; only errors of reading the file
    /// itself are thrown.
    /// </summary>
    /// <param name="file">The file, from its start. Nothing else may read it meanwhile. It stays open.</param>
    /// <param name="password">To open it with; null for none.</param>
    /// <param name="depth">How much to look at.</param>
    /// <param name="cancellationToken">Stops the check.</param>
    public static SafetyReport Scan(Stream file, string? password, SafetyScanDepth depth, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        var findings = new SafetyFindings();
        FileEndsCheck.Run(file, findings);
        file.Position = 0;
        try
        {
            using var document = PdfDocument.Open(file, new PdfOpenOptions { UserPassword = password });
            cancellationToken.ThrowIfCancellationRequested();
            Check(document, findings, depth, cancellationToken);
            return new(findings.ToList());
        }
        catch (PdfPasswordException ex)
        {
            return new(findings.ToList(), ex.Message, NeedsPassword: true);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not IOException)
        {
            return new(findings.ToList(), ex.Message);
        }
    }

    /// <summary>Checks a document that is open already.</summary>
    internal static void Check(PdfDocument document, SafetyFindings findings, SafetyScanDepth depth, CancellationToken cancellationToken)
    {
        foreach (var warning in document.LoadWarnings)
            findings.Add(SafetyFindingKind.Repaired, warning);
        Part(() =>
        {
            if (document.Pages.ListContainsItself)
                findings.Add(SafetyFindingKind.Repaired, Messages.ItsPageListContainsItself);
        });
        // Each part by itself: a damaged page tree must not hide an attached program.
        var attachments = new AttachmentCheck(document, findings);
        Part(attachments.OfDocument);
        Part(() => FormData(document, findings));
        Part(() =>
        {
            var actions = new ActionCheck(document, findings, attachments, cancellationToken);
            try
            {
                actions.Run();
            }
            finally
            {
                if (actions.Scripts > 0)
                    findings.Add(SafetyFindingKind.Scripts, count: actions.Scripts);
            }
        });
        if (depth == SafetyScanDepth.WholeFile)
            Part(new StoredDataCheck(document, findings, attachments, cancellationToken).Run);

        void Part(Action check)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                check();
            }
            catch (PdfParseException ex)
            {
                findings.Add(SafetyFindingKind.UnreadablePages, ex.Message);
            }
        }
    }

    /// <summary>XFA data is XML, and an XML file can ask its reader for other files.</summary>
    private static void FormData(PdfDocument document, SafetyFindings findings)
    {
        var form = document.ResolveUndecoded(document.Catalog.ResolveDictionary(document, "AcroForm")?.GetOptional("XFA") ?? PdfNull.Instance);
        var streams = form is PdfArray parts ? parts.Select(document.ResolveUndecoded).OfType<PdfStream>() : form is PdfStream one ? [one] : [];
        var left = MaxFormBytes;
        foreach (var stream in streams)
        {
            if (stream.DecodesToMoreThan(left))
                return;
            var data = stream.DecodedDataOrEmpty;
            left -= data.Length;
            var text = Encoding.Latin1.GetString(data);
            if (ExternalEntity(text) is { } outside)
                findings.Add(SafetyFindingKind.FormReadsOutsideFile, outside);
            if (ScriptCheck.FindKnownAttack(text) is { } attack)
                findings.Add(SafetyFindingKind.AttackScript, attack);
        }
    }

    /// <summary>The address of the first <c>&lt;!ENTITY name SYSTEM "address"&gt;</c>.</summary>
    private static string? ExternalEntity(string xml)
    {
        for (var at = xml.IndexOf("<!ENTITY", StringComparison.Ordinal); at >= 0; at = xml.IndexOf("<!ENTITY", at + 1, StringComparison.Ordinal))
        {
            var end = xml.IndexOf('>', at);
            var entity = end < 0 ? xml[at..] : xml[at..end];
            if (entity.Contains("SYSTEM", StringComparison.Ordinal) || entity.Contains("PUBLIC", StringComparison.Ordinal))
                return entity.Split('"', '\'') is { Length: > 2 } quoted ? quoted[^2] : "";
        }
        return null;
    }
}
