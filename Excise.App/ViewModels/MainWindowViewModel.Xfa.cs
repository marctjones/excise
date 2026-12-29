using System.Collections.Generic;
using System.ComponentModel;
using Excise.Core.Document;
using Excise.App.Models;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The XFA form banner (#1547) on the main view-model: it lives in
/// <see cref="XfaNoticeViewModel"/> (#2150). These members forward to it under their original
/// names so XAML bindings and tests are unchanged.
/// </summary>
internal partial class MainWindowViewModel : IXfaNoticeHost
{
    internal const string DynamicXfaNoticeTitle = XfaNoticeViewModel.DynamicXfaNoticeTitle;
    internal const string DynamicXfaNoticeMessage = XfaNoticeViewModel.DynamicXfaNoticeMessage;
    internal const string LaidOutXfaNoticeTitle = XfaNoticeViewModel.LaidOutXfaNoticeTitle;
    internal const string LaidOutXfaNoticeMessage = XfaNoticeViewModel.LaidOutXfaNoticeMessage;
    internal const string LaidOutSavedCopyXfaNoticeMessage = XfaNoticeViewModel.LaidOutSavedCopyXfaNoticeMessage;
    internal const string IncompleteXfaNoticeTitle = XfaNoticeViewModel.IncompleteXfaNoticeTitle;
    internal const string IncompleteXfaNoticeMessage = XfaNoticeViewModel.IncompleteXfaNoticeMessage;
    internal const string CannotCompleteXfaNoticeTitle = XfaNoticeViewModel.CannotCompleteXfaNoticeTitle;
    internal const string CertifiedXfaNoticeSuffix = XfaNoticeViewModel.CertifiedXfaNoticeSuffix;
    internal const string CertificationRemovedToastTitle = XfaNoticeViewModel.CertificationRemovedToastTitle;
    internal const string StaticXfaNoticeTitle = XfaNoticeViewModel.StaticXfaNoticeTitle;
    internal const string StaticXfaNoticeMessage = XfaNoticeViewModel.StaticXfaNoticeMessage;

    /// <summary>The XFA banner. Raises the same property names as the forwarding members below.</summary>
    internal XfaNoticeViewModel XfaNotice { get; private set; }

    /// <inheritdoc cref="XfaNoticeViewModel.XfaFormKind"/>
    public PdfXfaFormKind XfaFormKind => XfaNotice.XfaFormKind;

    /// <inheritdoc cref="XfaNoticeViewModel.IsXfaFormLaidOut"/>
    public bool IsXfaFormLaidOut => XfaNotice.IsXfaFormLaidOut;

    /// <inheritdoc cref="XfaNoticeViewModel.IsXfaNoticeOpen"/>
    public bool IsXfaNoticeOpen
    {
        get => XfaNotice.IsXfaNoticeOpen;
        set => XfaNotice.IsXfaNoticeOpen = value;
    }

    /// <inheritdoc cref="XfaNoticeViewModel.HasXfaLayoutWarnings"/>
    public bool HasXfaLayoutWarnings => XfaNotice.HasXfaLayoutWarnings;

    public string XfaNoticeTitle => XfaNotice.XfaNoticeTitle;

    public string XfaNoticeMessage => XfaNotice.XfaNoticeMessage;

    public NoticeSeverity XfaNoticeSeverity => XfaNotice.XfaNoticeSeverity;

    private void RefreshXfaNotice()
    {
        XfaNotice.RefreshXfaNotice();
        FormFields.RefreshXfaRowSections(); // #2032
    }

    /// <inheritdoc cref="FormFieldActions.XfaRowSections"/>
    public IReadOnlyList<XfaRowSection> XfaRowSections => FormFields.XfaRowSections;

    /// <inheritdoc cref="XfaFormRuns.IsNoticeOpen"/>
    public bool IsXfaScriptNoticeOpen => FormFields.XfaRuns.IsNoticeOpen;

    /// <inheritdoc cref="FormFieldActions.HasXfaRowSections"/>
    public bool HasXfaRowSections => FormFields.HasXfaRowSections;

    internal void ReportCertificationRemovals(IReadOnlyList<string>? removals) =>
        XfaNotice.ReportCertificationRemovals(removals);

    private void ClearXfaNotice()
    {
        XfaNotice.ClearXfaNotice();
        // #2032: not a refresh; on open the previous document is still current here.
        FormFields.ClearXfaRowSections();
    }

    /// <summary>Re-raises the banner's property changes under the same names.</summary>
    private void OnXfaNoticePropertyChanged(object? sender, PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);
}
