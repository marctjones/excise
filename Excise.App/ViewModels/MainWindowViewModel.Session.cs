using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reactive;
using Excise.App.Models;
using Excise.App.Workspace;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// #1551/#2814: this view model is one document session. Session state lives in
/// <see cref="SessionActions"/>. With no <see cref="SessionActions.SessionHost"/>
/// (a view model built on its own, as every single-window test does) each path behaves
/// exactly as it did before multi-document support existed. Android's several open
/// documents live on <c>SingleViewSession</c>, not on another partial of this type.
/// </summary>
internal partial class MainWindowViewModel
{
    private bool _sessionReleased;

    /// <summary>The workspace host, open-document menu, and this session's preferences.</summary>
    public SessionActions Session { get; private set; } = null!;

    /// <summary>The open document's path; empty when none is open.</summary>
    internal string CurrentFilePath => Document.WorkingPath;

    /// <summary>Ends the session (#2165); the session's DI scope calls this too. Idempotent.</summary>
    public void Dispose() => ReleaseSessionResources();

    /// <summary>
    /// The session is ending: close its document without a prompt (the
    /// caller already asked), and release what the view model owns directly.
    /// Scoped services are released by the session's scope.
    /// </summary>
    internal void ReleaseSessionResources()
    {
        if (_sessionReleased)
            return;
        _sessionReleased = true;

        try
        {
            DocumentClose.CloseDocument();
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Closing the document of an ending session failed");
        }

        RecoveryActions.Release();
        _documentService.DocumentReleased -= OnDocumentReleased;
        RecentFiles.Dispose();
        _thumbnailSession.Dispose();
        SignatureNotice.Dispose();
        RepairNotice.Dispose();
        PerformancePrefs.Release();
        _logger.LogInformation("Document session released");
    }
}
