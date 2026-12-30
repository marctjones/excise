using Excise.Core.Document;
using Excise.Core.Document.Signing;
using Excise.Signatures;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Excise.App.Services;

/// <summary>Checks the certificate signatures of a file on disk, off the UI thread and without the network.</summary>
internal sealed class SignatureVerificationWorkflowService
{
    private readonly SignatureVerificationService _signatureService;
    private readonly SignatureVerificationSummaryFormatter _summaryFormatter;

    public SignatureVerificationWorkflowService(
        SignatureVerificationService signatureService,
        SignatureVerificationSummaryFormatter summaryFormatter)
    {
        ArgumentNullException.ThrowIfNull(signatureService);
        ArgumentNullException.ThrowIfNull(summaryFormatter);
        _signatureService = signatureService;
        _summaryFormatter = summaryFormatter;
    }

    /// <summary>
    /// What to know before signing <paramref name="path"/> again (#2560): what the signatures in it
    /// allow, and whether one of them no longer matches the file.
    /// </summary>
    public (SigningRules Rules, bool HasBrokenSignature) CheckBeforeSigning(string path)
    {
        SigningRules rules;
        using (var document = PdfDocument.Open(path))
            rules = SigningRules.For(document);
        var isBroken = rules.Signers.Count > 0 && rules.Refusal == null
            && _signatureService.VerifySignatures(path).Any(r => r.State == SignatureVerificationState.Invalid);
        return (rules, isBroken);
    }

    /// <summary>
    /// Check every signature. A file that cannot be read gives a report that says so.
    /// </summary>
    /// <param name="path">The PDF.</param>
    /// <param name="signedFilePath">The <c>.p7m</c> file it was taken out of, whose signatures count too; null for none.</param>
    /// <param name="userPassword">The PDF's password.</param>
    /// <param name="cancellationToken">Stops the check.</param>
    /// <exception cref="OperationCanceledException">Cancelled, when the document was closed.</exception>
    public Task<SignatureReport> CheckAsync(
        string path, string? signedFilePath, string? userPassword, CancellationToken cancellationToken) =>
        Task.Run(() => new SignatureReport(signedFilePath == null
            ? _signatureService.VerifySignatures(path, userPassword, cancellationToken)
            : _signatureService.VerifyEnvelope(signedFilePath, path, userPassword, cancellationToken)), cancellationToken);

    /// <summary>Check the signatures around a file that is no PDF.</summary>
    public Task<SignatureReport> CheckSignedFileAsync(string signedFilePath, byte[] content, CancellationToken cancellationToken) =>
        Task.Run(() => new SignatureReport(_signatureService.VerifyEnvelope(signedFilePath, content, cancellationToken)), cancellationToken);

    /// <summary>Every technical fact about one signature, for the window's collapsed part.</summary>
    public string TechnicalDetails(CheckedSignature signature) => _summaryFormatter.Format([signature.Result]);
}
