using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// Document Properties (#2498): the file's description, which can be edited, and what the file is.
/// An edit is one undo step and counts as a change, so Save writes it.
/// </summary>
internal partial class MainWindowViewModel
{
    private Task ShowDocumentPropertiesAsync() => DocumentProperties.ShowDocumentPropertiesAsync();
}
