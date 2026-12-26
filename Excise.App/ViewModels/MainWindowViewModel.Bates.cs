using System;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.Core.Editing;

namespace Excise.App.ViewModels;

/// <summary>
/// #1306 — Bates numbering. The job lives on <see cref="BatesActions"/>; these members forward.
/// </summary>
internal partial class MainWindowViewModel
{
    internal BatesActions Bates { get; private set; } = null!;

    /// <summary>
    /// Test seam: supply the options directly instead of showing the dialog.
    /// Returns <c>null</c> to simulate the user cancelling.
    /// </summary>
    internal Func<BatesOptions?>? BatesOptionsOverride { get; set; }

    /// <summary>
    /// Document ▸ Bates Numbering… — collect settings, then stamp every page.
    /// </summary>
    private Task ApplyBatesNumberingAsync() => Bates.ApplyBatesNumberingAsync();

    internal void ApplyBatesNumbering(BatesOptions options) => Bates.ApplyBatesNumbering(options);
}
