using System.Threading.Tasks;
using Excise.App.SingleView;

namespace Excise.App.ViewModels;

/// <summary>Giving another app the document as it is on screen (#2695). The job lives on <see cref="DocumentShareActions"/>.</summary>
internal partial class MainWindowViewModel
{
    internal DocumentShareActions ShareOut { get; private set; } = null!;

    /// <summary>Null where the app has nothing to share with.</summary>
    internal SharedCopies? SharedCopies
    {
        get => ShareOut.SharedCopies;
        set => ShareOut.SharedCopies = value;
    }

    /// <inheritdoc cref="DocumentShareActions.ShareAsync"/>
    internal Task ShareAsync() => ShareOut.ShareAsync();
}
