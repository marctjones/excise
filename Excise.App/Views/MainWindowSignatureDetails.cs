using System;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The signature toast's button (#2598, #2840): open the certificate-signature details.</summary>
internal sealed class MainWindowSignatureDetails
{
    private readonly MainWindow _window;

    internal MainWindowSignatureDetails(MainWindow window) => _window = window;

    internal void OnSignatureDetailsRequested(object? sender, EventArgs e) =>
        _ = (_window.DataContext as MainWindowViewModel)?.SignatureNotice.ShowDetailsAsync();
}
