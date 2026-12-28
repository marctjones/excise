using System.Linq;

namespace Excise.App.ViewModels;

/// <summary>The banner shown when the parser had to repair a document to open it (#2276).</summary>
internal sealed class RepairNoticeActions
{
    private readonly MainWindowViewModel _vm;

    internal RepairNoticeActions(MainWindowViewModel vm) => _vm = vm;

    internal void ShowOnOpen()
    {
        var warnings = _vm.PdfCoreDocument?.LoadWarnings;
        if (warnings is not { Count: > 0 })
        {
            _vm.ClearRepairNotice();
            return;
        }

        _vm.SetRepairNotice(string.Join(" ", warnings.Distinct()) +
            " Other readers may show this file differently, and a redaction covers only what the repair recovered.");
    }
}
