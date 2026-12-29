using Excise.Core.Signatures;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;

namespace Excise.App.Composition;

/// <summary>
/// Owns the production service graph for the Excise desktop application.
/// Keeping construction here prevents a missing registration from silently
/// selecting a different <see cref="MainWindowViewModel"/> constructor.
/// </summary>
internal static class ApplicationComposition
{
    internal static IServiceCollection AddExciseApplicationServices(
        this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // #1551: one dependency-injection SCOPE per document session
        // (DocumentSessionFactory). Everything that carries the state of one
        // document, or belongs to the window that shows it, is scoped, so two
        // open documents never share it. ValidateScopes (App.axaml.cs) rejects
        // a scoped service resolved from the root, which is what keeps a later
        // registration from quietly making one of these app-wide again.
        services.AddScoped<PdfDocumentService>();
        services.AddScoped<DocumentSearchSession>();
        services.AddScoped<DocumentTextIndexSession>();
        services.AddScoped<PageOrganizationWorkflowService>();
        services.AddScoped<AnnotationWorkflowService>();
        services.AddScoped<SignatureVerificationWorkflowService>();
        services.AddScoped<ToastService>();

        // Stateless, or app-wide by design.
        services.AddSingleton<IPageImageRenderer, PageImageRenderer>();
        services.AddSingleton<RedactionService>();
        services.AddSingleton<RedactedCopyDialogFormatter>();
        services.AddSingleton<RedactionWorkflowService>();
        services.AddSingleton<PdfTextExtractionService>();
        services.AddSingleton<PdfSearchService>();
        services.AddSingleton(sp =>
        {
            var logger = sp.GetRequiredService<ILogger<SignatureVerificationService>>();
            return new SignatureVerificationService(
                msg => logger.LogInformation("{Message}", msg), new UserTrustEvaluator(sp.GetRequiredService<KnownCertificates>()));
        });
        services.AddSingleton<SignatureVerificationSummaryFormatter>();
        services.AddSingleton<DocumentImageExportWorkflowService>();
        services.AddSingleton<FilenameSuggestionService>();
        // #1481: one instance, shared by every session (close/replace) and the
        // cache-trim coordinators (OS pressure), so their requests coalesce.
        services.AddSingleton(_ => new ReleasedMemoryReclaimer());

        // The program that starts the app replaces these with the system's own (Excise.Desktop's
        // DesktopServices). Explicit factories below for the same reason as the host adapters: internal types.
        services.AddSingleton<Excise.App.Services.Printing.IDocumentPrinter>(
            _ => new Excise.App.Services.Printing.UnsupportedDocumentPrinter());
        services.AddSingleton<Workspace.IFileManager>(_ => new Workspace.NoFileManager());
        services.AddSingleton<Services.Assistant.ISecretStore>(_ => new Services.Assistant.SessionSecretStore());
        services.AddSingleton<Services.Assistant.ILanguageModels>(_ => new Services.Assistant.NoLanguageModels());
        services.AddSingleton(provider => new Excise.App.Services.Printing.DocumentPrintWorkflowService(
            provider.GetRequiredService<RedactionWorkflowService>(),
            provider.GetRequiredService<Excise.App.Services.Printing.IDocumentPrinter>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Excise.App.Services.Printing.DocumentPrintWorkflowService>>()));

        // Host and persistence adapters (#1500 steps 1-2). Explicit factories,
        // like ReleasedMemoryReclaimer above: these types and their constructors
        // are internal (design principle "new units are internal in Phase A"),
        // and Microsoft.Extensions.DependencyInjection only discovers PUBLIC
        // constructors.
        //
        // The window host is one instance PER SESSION (#1551): the session
        // points it at the window that shows the document, and the file
        // picker and the dialog service resolve their owner from that same
        // instance, so a dialog opened from the second window is owned by the
        // second window.
        services.AddScoped<IWindowHost>(_ => new AvaloniaWindowHost());
        services.AddScoped<IFilePicker>(provider => new AvaloniaFilePicker(
            provider.GetRequiredService<IWindowHost>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AvaloniaFilePicker>>()));
        // #2150: the app's modal windows, owned through the same per-session host.
        services.AddScoped<IDialogPresenter>(provider => new AvaloniaDialogPresenter(
            provider.GetRequiredService<IWindowHost>()));
        services.AddScoped<IUserDialogService>(provider => new AvaloniaUserDialogService(
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AvaloniaUserDialogService>>(),
            provider.GetRequiredService<IWindowHost>()));
        services.AddSingleton<ITextClipboard>(_ => new AvaloniaTextClipboard());
        services.AddSingleton<IImageClipboard>(_ => new AvaloniaImageClipboard());
        services.AddSingleton<IAnnotationClipboard>(_ => new AvaloniaAnnotationClipboard());
        services.AddSingleton<ISettingsStore>(provider =>
            new FileSettingsStore(provider.GetRequiredService<ILogger<FileSettingsStore>>()));
        services.AddSingleton<IRecentFilesStore>(_ => new FileRecentFilesStore());
        services.AddSingleton<RecentFilesList>();
        services.AddSingleton<BookmarkStore>();
        services.AddSingleton<SignatureStore>();
        services.AddSingleton<KnownCertificates>();
        // #2664: one per process, which its lock file stands for.
        services.AddSingleton<Services.Recovery.RecoveryStore>();
        services.AddSingleton<Services.Recovery.UnsavedWorkList>();
        services.AddSingleton<IInstalledCertificates, InstalledCertificates>();

        // One view model per document session. Use an explicit factory so
        // constructor selection cannot fall back to MainWindowViewModel's
        // temporary test/design-time graph when a production registration is
        // missing.
        services.AddScoped(CreateMainWindowViewModel);

        // The application's open documents (#1463).
        services.AddSingleton(provider => new Workspace.DocumentSessionFactory(
            provider.GetRequiredService<IServiceScopeFactory>()));
        services.AddSingleton(provider => new Workspace.DocumentWorkspace(
            provider.GetRequiredService<Workspace.DocumentSessionFactory>(),
            provider.GetRequiredService<ISettingsStore>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Workspace.DocumentWorkspace>>(),
            provider.GetRequiredService<Workspace.IFileManager>()));

        return services;
    }

    /// <summary>
    /// Replace what needs windows and file paths, for a system that gives the app one screen (#2678).
    /// Call it after <see cref="AddExciseApplicationServices"/>: the last registration wins.
    /// </summary>
    internal static IServiceCollection UseSingleView(
        this IServiceCollection services, SingleView.IContentDocuments? documents,
        Func<Microsoft.Extensions.Logging.ILoggerFactory, Excise.App.Services.Printing.IDocumentPrinter>? createPrinter = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (createPrinter != null)
            services.AddSingleton(provider => createPrinter(
                provider.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>()));
        services.AddScoped<IWindowHost>(_ => new SingleView.SingleViewHost());
        services.AddSingleton(provider => new SingleView.OpenedCopies(
            documents ?? throw new InvalidOperationException("Nothing supplies this system's documents."),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SingleView.OpenedCopies>>()));
        services.AddSingleton(provider => new SingleView.SharedCopies(
            documents ?? throw new InvalidOperationException("Nothing supplies this system's documents."),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SingleView.SharedCopies>>()));
        services.AddScoped<IFilePicker>(provider => new SingleView.SingleViewFilePicker(
            provider.GetRequiredService<IWindowHost>(),
            provider.GetRequiredService<SingleView.OpenedCopies>(),
            provider.GetRequiredService<ToastService>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SingleView.SingleViewFilePicker>>()));
        services.AddScoped<IDialogPresenter>(provider => new SingleView.PanelDialogPresenter(
            provider.GetRequiredService<IWindowHost>(),
            provider.GetRequiredService<ToastService>()));
        return services;
    }

    private static MainWindowViewModel CreateMainWindowViewModel(
        IServiceProvider services) =>
        new(
            services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MainWindowViewModel>>(),
            services.GetRequiredService<PdfDocumentService>(),
            services.GetRequiredService<RedactedCopyDialogFormatter>(),
            services.GetRequiredService<RedactionWorkflowService>(),
            services.GetRequiredService<PdfTextExtractionService>(),
            services.GetRequiredService<DocumentSearchSession>(),
            services.GetRequiredService<DocumentTextIndexSession>(),
            services.GetRequiredService<FilenameSuggestionService>(),
            services.GetRequiredService<ToastService>(),
            services.GetRequiredService<IUserDialogService>(),
            services.GetRequiredService<SignatureVerificationWorkflowService>(),
            services.GetRequiredService<PageOrganizationWorkflowService>(),
            services.GetRequiredService<DocumentImageExportWorkflowService>(),
            services.GetRequiredService<AnnotationWorkflowService>(),
            services.GetRequiredService<ReleasedMemoryReclaimer>(),
            services.GetRequiredService<Excise.App.Services.Printing.DocumentPrintWorkflowService>(),
            services.GetRequiredService<IFilePicker>(),
            services.GetRequiredService<IWindowHost>(),
            services.GetRequiredService<ITextClipboard>(),
            services.GetRequiredService<IImageClipboard>(),
            services.GetRequiredService<IAnnotationClipboard>(),
            services.GetRequiredService<ISettingsStore>(),
            services.GetRequiredService<RecentFilesList>(),
            services.GetRequiredService<BookmarkStore>(),
            services.GetRequiredService<SignatureStore>(),
            services.GetRequiredService<IInstalledCertificates>(),
            services.GetRequiredService<KnownCertificates>(),
            services.GetRequiredService<IDialogPresenter>(),
            services.GetService<Services.Recovery.UnsavedWorkList>(),
            services.GetRequiredService<Services.Assistant.ILanguageModels>(),
            services.GetRequiredService<Services.Assistant.ISecretStore>());
}
