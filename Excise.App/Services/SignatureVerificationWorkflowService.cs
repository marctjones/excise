using Excise.Core.Document;
using Excise.Core.Signatures;
using Microsoft.Extensions.Logging;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace Excise.App.Services;

internal sealed class SignatureVerificationWorkflowService
{
    private readonly SignatureVerificationService _signatureService;
    private readonly SignatureVerificationSummaryFormatter _summaryFormatter;
    private readonly IUserDialogService _dialogService;
    private readonly ILogger<SignatureVerificationWorkflowService> _logger;

    public SignatureVerificationWorkflowService(
        SignatureVerificationService signatureService,
        SignatureVerificationSummaryFormatter summaryFormatter,
        IUserDialogService dialogService,
        ILogger<SignatureVerificationWorkflowService> logger)
    {
        ArgumentNullException.ThrowIfNull(signatureService);
        ArgumentNullException.ThrowIfNull(summaryFormatter);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(logger);

        _signatureService = signatureService;
        _summaryFormatter = summaryFormatter;
        _dialogService = dialogService;
        _logger = logger;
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

    public async Task VerifyAsync(bool isDocumentLoaded, string? currentFilePath)
    {
        if (!isDocumentLoaded || string.IsNullOrEmpty(currentFilePath))
        {
            _logger.LogWarning("No document loaded for signature verification");
            return;
        }

        try
        {
            _logger.LogInformation("Verifying digital signatures");

            var results = _signatureService.VerifySignatures(currentFilePath);
            if (results.Count == 0)
            {
                _logger.LogInformation("No digital signatures found in document");
                await _dialogService.ShowMessageAsync("Verify Signatures", "No digital signatures were found in this document.");
                return;
            }

            _logger.LogInformation("Found {SignatureCount} signatures", results.Count);
            await _dialogService.ShowMessageAsync("Verify Signatures", _summaryFormatter.Format(results));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error verifying signatures");
            await _dialogService.ShowMessageAsync("Verify Signatures", $"Signature verification failed: {ex.Message}");
        }
#pragma warning restore CA1031
    }
}
