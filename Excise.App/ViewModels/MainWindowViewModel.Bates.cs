using System;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.Authoring.Editing;

namespace Excise.App.ViewModels;

/// <summary>
/// #1306 — Bates numbering. The job lives on <see cref="BatesActions"/>; these members forward.
/// </summary>
internal partial class MainWindowViewModel
{
    internal BatesActions Bates { get; private set; } = null!;

    /// <inheritdoc cref="BatesActions.OptionsOverride"/>
    internal Func<BatesOptions?>? BatesOptionsOverride
    {
        get => Bates.OptionsOverride;
        set => Bates.OptionsOverride = value;
    }

    /// <summary>
    /// Document ▸ Bates Numbering… — collect settings, then stamp every page.
    /// </summary>
    private Task ApplyBatesNumberingAsync() => Bates.ApplyBatesNumberingAsync();

    internal void ApplyBatesNumbering(BatesOptions options) => Bates.ApplyBatesNumbering(options);
}
