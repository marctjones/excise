using System.Collections.Generic;
using System.ComponentModel;
using Excise.Core.Document;
using Excise.App.Models;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The XFA form banner (#1547). It lives in <see cref="XfaNoticeViewModel"/>
/// (#2150); here is when it is read and cleared together with the form's rows.
/// </summary>
internal partial class MainWindowViewModel
{
    /// <summary>The XFA banner.</summary>
    public XfaNoticeViewModel XfaNotice { get; private set; }

    private void RefreshXfaNotice()
    {
        XfaNotice.RefreshXfaNotice();
        FormFields.RefreshXfaRowSections(); // #2032
    }

    private void ClearXfaNotice()
    {
        XfaNotice.ClearXfaNotice();
        // #2032: not a refresh; on open the previous document is still current here.
        FormFields.ClearXfaRowSections();
    }
}
