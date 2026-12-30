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
/// <see cref="SessionActions"/>. These members forward to it under their original names,
/// so bindings, Preferences and tests are unchanged. With no <see cref="SessionHost"/>
/// (a view model built on its own, as every single-window test does) each path behaves
/// exactly as it did before multi-document support existed. Android's several open
/// documents live on <c>SingleViewSession</c>, not on another partial of this type.
/// </summary>
internal partial class MainWindowViewModel : ISessionActionsHost
{
    private bool _sessionReleased;

    /// <summary>The workspace host, open-document menu, and this session's preferences.</summary>
    internal SessionActions Session { get; private set; } = null!;

    /// <inheritdoc cref="SessionActions.SessionHost"/>
    internal IDocumentSessionHost? SessionHost
    {
        get => Session.SessionHost;
        set => Session.SessionHost = value;
    }

    /// <inheritdoc cref="SessionActions.WindowPreferencesApplied"/>
    internal bool WindowPreferencesApplied
    {
        get => Session.WindowPreferencesApplied;
        set => Session.WindowPreferencesApplied = value;
    }

    /// <summary>The open document's path; empty when none is open.</summary>
    internal string CurrentFilePath => Document.WorkingPath;

    /// <inheritdoc cref="SessionActions.DocumentOpenMode"/>
    internal DocumentOpenMode DocumentOpenMode
    {
        get => Session.DocumentOpenMode;
        set => Session.DocumentOpenMode = value;
    }

    /// <inheritdoc cref="SessionActions.FasterPageTurns"/>
    internal bool FasterPageTurns
    {
        get => Session.FasterPageTurns;
        set => Session.FasterPageTurns = value;
    }

    /// <inheritdoc cref="SessionActions.RunFormCalc"/>
    internal bool RunFormCalc
    {
        get => Session.RunFormCalc;
        set => Session.RunFormCalc = value;
    }

    /// <inheritdoc cref="SessionActions.OpenDocuments"/>
    internal IReadOnlyList<OpenDocumentEntry> OpenDocuments => Session.OpenDocuments;

    /// <inheritdoc cref="SessionActions.ActivateOpenDocumentCommand"/>
    internal ReactiveCommand<OpenDocumentEntry, Unit> ActivateOpenDocumentCommand => Session.ActivateOpenDocumentCommand;

    /// <inheritdoc cref="SessionActions.CanSwitchTabs"/>
    internal bool CanSwitchTabs => Session.CanSwitchTabs;

    /// <inheritdoc cref="SessionActions.SwitchTab"/>
    internal void SwitchTab(int step) => Session.SwitchTab(step);

    /// <inheritdoc cref="SessionActions.MoveToNewWindowCommand"/>
    internal ReactiveCommand<Unit, Unit> MoveToNewWindowCommand => Session.MoveToNewWindowCommand;

    /// <inheritdoc cref="SessionActions.OpenInNewTabCommand"/>
    internal ReactiveCommand<Unit, Unit> OpenInNewTabCommand => Session.OpenInNewTabCommand;

    /// <inheritdoc cref="SessionActions.MergeAllWindowsCommand"/>
    internal ReactiveCommand<Unit, Unit> MergeAllWindowsCommand => Session.MergeAllWindowsCommand;

    /// <inheritdoc cref="SessionActions.OpenDocumentMenuItems"/>
    public ObservableCollection<MenuEntry> OpenDocumentMenuItems => Session.OpenDocumentMenuItems;

    /// <inheritdoc cref="SessionActions.OpenDocumentMenuHeader"/>
    internal static string OpenDocumentMenuHeader(OpenDocumentEntry document) =>
        SessionActions.OpenDocumentMenuHeader(document);

    /// <inheritdoc cref="SessionActions.OpenDocumentAccessibleName"/>
    internal static string OpenDocumentAccessibleName(OpenDocumentEntry document) =>
        SessionActions.OpenDocumentAccessibleName(document);

    /// <inheritdoc cref="SessionActions.NotifyOpenDocumentsChanged"/>
    internal void NotifyOpenDocumentsChanged() => Session.NotifyOpenDocumentsChanged();

    /// <inheritdoc cref="SessionActions.ApplyDocumentOpenModePreference"/>
    internal void ApplyDocumentOpenModePreference(string? mode) => Session.ApplyDocumentOpenModePreference(mode);

    /// <inheritdoc cref="SessionActions.Language"/>
    internal InterfaceLanguage Language
    {
        get => Session.Language;
        set => Session.Language = value;
    }

    /// <inheritdoc cref="SessionActions.Appearance"/>
    internal AppearanceMode Appearance
    {
        get => Session.Appearance;
        set => Session.Appearance = value;
    }

    /// <inheritdoc cref="SessionActions.ReduceMotion"/>
    public bool ReduceMotion
    {
        get => Session.ReduceMotion;
        set => Session.ReduceMotion = value;
    }

    /// <inheritdoc cref="SessionActions.TranslucentSidebar"/>
    public bool TranslucentSidebar
    {
        get => Session.TranslucentSidebar;
        set => Session.TranslucentSidebar = value;
    }

    /// <inheritdoc cref="SessionActions.ApplyAppearancePreference"/>
    internal void ApplyAppearancePreference(string? mode) => Session.ApplyAppearancePreference(mode);

    private void InitializeSession()
    {
        Session.PropertyChanged += OnSessionPropertyChanged;
        Session.Initialize();
    }

    /// <summary>Re-raises the session's property changes under the same names.</summary>
    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);

    void ISessionActionsHost.RaiseRecentFileBindings()
    {
        this.RaisePropertyChanged(nameof(HasRecentFiles));
        this.RaisePropertyChanged(nameof(RecentFileMenuItems));
        this.RaisePropertyChanged(nameof(StartScreenFiles));
    }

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

        ReleaseRecovery();
        _documentService.DocumentReleased -= OnDocumentReleased;
        Session.Release();
        _thumbnailSession.Dispose();
        SignatureNotice.Dispose();
        RepairNotice.Dispose();
        PerformanceSettingsApplied = null;
        _logger.LogInformation("Document session released");
    }
}
