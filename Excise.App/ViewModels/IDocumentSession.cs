namespace Excise.App.ViewModels;

/// <summary>One open document as the tabs and the review of unsaved changes know it.</summary>
internal interface IDocumentSession
{
    MainWindowViewModel ViewModel { get; }

    /// <summary>The full path of the open document, or null when none is open.</summary>
    string? FilePath { get; }

    bool IsDisposed { get; }
}
