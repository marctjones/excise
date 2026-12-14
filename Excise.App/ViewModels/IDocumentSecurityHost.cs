using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="DocumentSecurityActions"/> needs from the window's view-model: the document
/// name that seeds the suggested file name, and showing the Security dialog over the window.
/// </summary>
internal interface IDocumentSecurityHost
{
    string DocumentName { get; }

    /// <summary>Show the dialog modally over the main window; returns at once when there is none.</summary>
    Task ShowSecurityDialogAsync(SecurityDialogViewModel dialog);
}
