using Excise.App.Models;
using Excise.Core.Forms;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>The banner for a form with field scripts excise does not run (#2369).</summary>
internal sealed class FormScriptsNoticeActions
{
    private readonly MainWindowViewModel _vm;

    internal FormScriptsNoticeActions(MainWindowViewModel vm) => _vm = vm;

    internal void ShowOnOpen()
    {
        _vm.ClearFormScriptsNotice();
        if (_vm.PdfCoreDocument is not { } document || !_vm.HasFormFields)
            return;
        try
        {
            var (calculated, others) = FormFieldScripts.FindNotRun(document);
            if (FormFieldScripts.DescribeNotRun(calculated, others) is not { } message)
                return;
            _vm.SetFormScriptsNotice(
                calculated.Count > 0 ? NoticeSeverity.Warning : NoticeSeverity.Informational,
                message);
        }
        catch (System.Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _vm._logger.LogWarning(ex, "Reading the form's scripts failed");
        }
    }
}
