using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Objects.IO;
using Excise.Objects.Primitives;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// A <c>.p7m</c> file that holds something else than a PDF, such as an invoice in XML: say what it is and who
/// signed it, and offer to save it. Excise does not open it, and marks what it saves as downloaded.
/// </summary>
internal sealed class SignedFileContentActions(
    ILogger logger, SignatureVerificationWorkflowService signatures, IFilePicker filePicker,
    IUserDialogService dialogService, ToastService toastService)
{
    internal async Task OfferToSaveAsync(string signedPath, byte[] content)
    {
        var (kind, fileName) = SignedFileContent.Describe(signedPath, content);
        var name = UnicodeTextSafety.EscapeForDisplay(Path.GetFileName(signedPath));
        var report = await CheckAsync(signedPath, content);
        if (!await dialogService.ShowConfirmAsync(
                Strings.NotAPDF,
                UiText.Format(Strings.HoldsWhichExciseCantShowDo, name, kind, report.Title, report.Message)))
            return;

        var target = await filePicker.SaveFileAsync(new SaveFileRequest { Title = Strings.SaveFile, SuggestedFileName = fileName });
        if (string.IsNullOrWhiteSpace(target))
            return;
        try
        {
            await Task.Run(() => AtomicFileReplace.Write(target, stream => stream.Write(content)));
            DownloadedFileMark.Apply(target, logger);
            toastService.ShowSuccess(UiText.Format(Strings.Saved2, Path.GetFileName(target)));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to save the content of {SignedPath} to {Path}", signedPath, target);
            toastService.ShowError(Strings.CouldNotSaveTheFile, ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task<SignatureReport> CheckAsync(string signedPath, byte[] content)
    {
        try
        {
            return await signatures.CheckSignedFileAsync(signedPath, content, CancellationToken.None);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "The signature check of {Path} failed", signedPath);
            return new SignatureReport([new() { StatusMessage = ex.Message }]);
        }
    }
}
