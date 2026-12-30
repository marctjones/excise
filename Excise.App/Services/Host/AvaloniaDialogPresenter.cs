using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Excise.App.ViewModels;
using Excise.App.Views;

namespace Excise.App.Services.Host;

/// <summary>The production <see cref="IDialogPresenter"/>: Avalonia windows over the host's main window.</summary>
internal sealed class AvaloniaDialogPresenter : IDialogPresenter
{
    private readonly IWindowHost _windowHost;

    internal AvaloniaDialogPresenter(IWindowHost windowHost)
    {
        _windowHost = windowHost ?? throw new ArgumentNullException(nameof(windowHost));
    }

    /// <inheritdoc />
    public bool HasOwner => _windowHost.MainWindow != null;

    /// <inheritdoc />
    public Task ShowDialogAsync(object dialogViewModel)
    {
        ArgumentNullException.ThrowIfNull(dialogViewModel);
        var owner = _windowHost.MainWindow;
        if (owner == null)
            return Task.CompletedTask;

        Window view = dialogViewModel switch
        {
            SecurityDialogViewModel => new SecurityDialog(),
            ReduceFileSizeDialogViewModel => new ReduceFileSizeDialog(),
            ApplyRedactionsDialogViewModel => new ApplyRedactionsDialog(),
            FindingsDialogViewModel => new FindingsDialog(),
            BatesNumberingDialogViewModel => new BatesNumberingDialog(),
            InsertPagesDialogViewModel => new InsertPagesDialog(),
            MovePagesDialogViewModel => new MovePagesDialog(),
            CropPagesDialogViewModel => new CropPagesDialog(),
            PictureWatermarkDialogViewModel => new PictureWatermarkDialog(),
            SplitDocumentDialogViewModel => new SplitDocumentDialog(),
            CombineDocumentsDialogViewModel => new CombineDocumentsDialog(),
            DocumentPropertiesDialogViewModel => new DocumentPropertiesDialog(),
            NewSignatureDialogViewModel => new NewSignatureDialog(),
            SignWithCertificateDialogViewModel => new SignWithCertificateDialog(),
            CertificateSignaturesDialogViewModel => new CertificateSignaturesDialog(),
            SignaturesDialogViewModel => new SignaturesDialog(),
            CertificatesDialogViewModel => new CertificatesDialog(),
            NewCertificateDialogViewModel => new NewCertificateDialog(),
            TrustCertificateDialogViewModel => new TrustCertificateDialog(),
            PreferencesViewModel => new PreferencesWindow(),
            _ => throw new ArgumentException(
                $"No dialog view for {dialogViewModel.GetType().Name}", nameof(dialogViewModel)),
        };
        view.DataContext = dialogViewModel;
        return view.ShowOwnedDialog(owner);
    }

    /// <inheritdoc />
    public void ShowAbout()
    {
        var owner = _windowHost.MainWindow;
        if (owner == null)
            return;

        // Modal so it acts like a standard "About…" dialog; the command does not wait for it.
        _ = new AboutWindow().ShowOwnedDialog(owner);
    }

    /// <inheritdoc />
    public void ShowKeyboardShortcuts(Models.KeyboardShortcutSheet sheet)
    {
        var owner = _windowHost.MainWindow;
        if (owner == null)
            return;

        _ = new KeyboardShortcutsDialog { DataContext = sheet }.ShowOwnedDialog(owner);
    }

    private UserGuideWindow? _userGuide;

    /// <inheritdoc />
    public void ShowUserGuide(Models.UserGuide guide)
    {
        if (_userGuide is { } open)
        {
            open.Activate();
            return;
        }
        var owner = _windowHost.MainWindow;
        if (owner == null)
            return;

        var window = new UserGuideWindow { DataContext = guide };
        window.Closed += (_, _) => _userGuide = null;
        _userGuide = window;
        WindowScalingWorkarounds.KeepRequestedSize(window, owner);
        window.Show(owner);
    }

    private InvoiceDataWindow? _invoiceData;

    /// <inheritdoc />
    public bool TryCloseInvoiceData()
    {
        if (_invoiceData is not { } open)
            return false;
        open.Close();
        _invoiceData = null;
        return true;
    }

    /// <inheritdoc />
    public void ShowInvoiceData(Models.InvoiceReport report)
    {
        var owner = _windowHost.MainWindow;
        if (owner == null)
            return;

        var window = new InvoiceDataWindow();
        window.Show(report);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_invoiceData, window))
                _invoiceData = null;
        };
        _invoiceData = window;
        WindowScalingWorkarounds.KeepRequestedSize(window, owner);
        window.Show(owner);
    }
}
