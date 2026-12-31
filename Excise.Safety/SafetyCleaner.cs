using Excise.Attachments;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Excise.Redaction.Removals;
using Excise.Redaction;
using Excise.Redaction.Localization;

namespace Excise.Safety;

/// <summary>A copy of a file without the hostile and damaged parts that the scan found in it.</summary>
/// <param name="Bytes">The PDF to save.</param>
/// <param name="Before">What the scan found in the file.</param>
/// <param name="After">What a second scan found in the copy. Nothing found does not mean that the copy is safe.</param>
/// <param name="ScriptsRemoved">All scripts of the document go when anything in it is suspicious.</param>
/// <param name="AttachmentsRemoved">All attachments go when one of them is suspicious.</param>
/// <param name="SignaturesRemoved">Certificate signatures the file had. They would not match the copy.</param>
/// <param name="NotRemoved">What could not be taken out, in the engine's words.</param>
internal sealed record SafetyCleanedCopy(
    byte[] Bytes, SafetyReport Before, SafetyReport After,
    int ScriptsRemoved, int AttachmentsRemoved, int SignaturesRemoved, IReadOnlyList<CarrierResult> NotRemoved)
{
    /// <summary>What was found in the file and is not in the copy.</summary>
    public IReadOnlyList<SafetyFinding> Removed =>
        [.. Before.Findings.Where(f => f.Level != SafetyLevel.Note && !Left.Any(l => l.Kind == f.Kind && l.Detail == f.Detail))];

    /// <summary>The hostile or damaged parts that the copy still has.</summary>
    public IReadOnlyList<SafetyFinding> Left => [.. After.Findings.Where(f => f.Level != SafetyLevel.Note)];
}

/// <summary>
/// Writes a copy of a PDF without what <see cref="SafetyScanner"/> finds suspicious or damaged in it.
/// </summary>
/// <remarks>
/// <para>The checks say themselves how to take out what they find. The copy is then written anew from what Excise
/// can read, which repairs the file's structure and leaves out whatever stood before or after the PDF.</para>
/// <para>In a file with signs of an attack all scripts go, not only the one that was noticed: a script can hide what
/// it does, and one can build another. Attachments go together, when one is a program or a script may open one:
/// such a script is there to make the user run what is attached. Ordinary links stay.</para>
/// </remarks>
internal static class SafetyCleaner
{
    /// <summary>Makes the copy in memory. Run it on a background thread.</summary>
    /// <param name="file">The file, from its start. Nothing else may read it meanwhile. It stays open.</param>
    /// <param name="password">To open it with; null for none.</param>
    /// <param name="encryption">
    /// For the copy, when <paramref name="file"/> is an unprotected snapshot of a protected document. A protected
    /// <paramref name="file"/> gives a copy with the same protection by itself.
    /// </param>
    /// <param name="authorize">Looks at the open document first, and throws when it may not be changed.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <exception cref="PdfPasswordException">It needs a password, or another one.</exception>
    /// <exception cref="Excise.Objects.Parsing.PdfParseException">It can't be opened, or none of its pages can be read.</exception>
    public static SafetyCleanedCopy Clean(
        Stream file, string? password = null, PdfEncryptionOptions? encryption = null, Action<PdfDocument>? authorize = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        var removals = new List<Action>();
        var findings = new SafetyFindings(removals);
        FileEndsCheck.Run(file, findings);
        file.Position = 0;
        using var document = PdfDocument.Open(file, new PdfOpenOptions { UserPassword = password });
        authorize?.Invoke(document);
        RequireAPage(document);
        SafetyScanner.Check(document, findings, SafetyScanDepth.WholeFile, cancellationToken);
        var before = new SafetyReport(findings.ToList());
        cancellationToken.ThrowIfCancellationRequested();

        document.Pages.LeaveOutMissingPages();
        var notRemoved = new List<CarrierResult>();
        var signatures = VoidedSignatures.Remove(document, keepsBoxes: true, notRemoved);
        foreach (var remove in removals)
            remove();
        var attachments = RemovesAttachments(before.Findings)
            ? RemoveAttachments(document, notRemoved) : 0;
        var scripts = before.Result == SafetyResult.Suspicious ? RemoveScripts(document, cancellationToken) : 0;
        document.InvalidateDerivedState(PdfDocumentDerivedStateScope.CatalogActionsAndNames);
        cancellationToken.ThrowIfCancellationRequested();

        // The saved bytes are checked, not the document in memory.
        var bytes = document.SaveToBytes();
        var after = SafetyScanner.Scan(new MemoryStream(bytes), null, SafetyScanDepth.WholeFile, cancellationToken);
        if (after.Result == SafetyResult.NotChecked)
            throw new Excise.Objects.Parsing.PdfParseException(after.NotCheckedReason ?? "The copy could not be read back.");
        encryption ??= document.IsEncrypted ? document.GetReEncryptionOptions(password) : null;
        return new(encryption == null ? bytes : document.SaveToBytes(encryption),
            before, after, scripts, attachments, signatures, notRemoved);
    }

    /// <summary>Whether a copy of a file with these findings loses its attachments.</summary>
    internal static bool RemovesAttachments(IEnumerable<SafetyFinding> findings) => findings.Any(f =>
        f.Kind is SafetyFindingKind.AttachedProgram or SafetyFindingKind.MisleadingAttachmentName or SafetyFindingKind.AttackScript
        || (f.Kind == SafetyFindingKind.ScriptActsByItself && f.Detail == ScriptCheck.OpensAttachmentDetail));

    /// <summary>A copy without pages would look like a success and show nothing.</summary>
    private static void RequireAPage(PdfDocument document)
    {
        try
        {
            if (document.PageCount > 0 && document.GetPage(1) != null)
                return;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            throw new Excise.Objects.Parsing.PdfParseException(Messages.NoPageToMakeACopyFrom, ex);
        }
        throw new Excise.Objects.Parsing.PdfParseException(Messages.NoPageToMakeACopyFrom);
    }

    private static int RemoveAttachments(PdfDocument document, List<CarrierResult> notRemoved)
    {
        // In a portfolio the attachments are the document, and nothing would be left.
        if (document.Catalog.GetOptional("Collection") != null)
        {
            notRemoved.Add(new CarrierResult("attachments", false, RedactionMessages.TheDocumentIsAPortfolioWhose));
            return 0;
        }
        return PdfAttachmentGraph.RemoveAll(document).Count(f => f.Disposition == AttachmentDisposition.Removed);
    }

    private static int RemoveScripts(PdfDocument document, CancellationToken cancellationToken)
    {
        var (scripts, _, _) = RedactionActionRemover.RemoveActions(
            document, removeScripts: true, removeExternal: false, keepAttachments: true, RedactionObjectGraph.ReachableDictionaries(document));
        // A script can also be where nothing runs it, such as in place of a page's content, or in an action that
        // plays a film. It is not counted, for most of these are the ones above, reached another way.
        foreach (var action in RedactionObjectGraph.ReachableDictionaries(document))
        {
            action.Remove("JS");
            if (action.ResolveName(document, "S") == "JavaScript")
                action.Remove("S");
        }
        return scripts + XfaCleaner.Run(document, cancellationToken);
    }
}
