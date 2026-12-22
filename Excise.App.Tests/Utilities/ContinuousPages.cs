using Avalonia.Controls;
using Avalonia.Controls.Presenters;

namespace Excise.App.Tests.Utilities;

internal static class ContinuousPages
{
    /// <summary>The page's Border inside a realized slot container, which a shadow decorator wraps (#2548).</summary>
    public static Border? BorderOf(Control? container)
    {
        var inner = container is ContentPresenter presenter ? presenter.Child : container;
        return inner as Border ?? (inner as Decorator)?.Child as Border;
    }
}
