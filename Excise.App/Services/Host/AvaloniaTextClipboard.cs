using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
// Load-bearing: Avalonia 12's SetTextAsync is an EXTENSION method
// (Avalonia.Input.Platform.ClipboardExtensions) on IClipboard, not an instance
// member, so it is unresolvable without this namespace in scope. Removing it as
// "unused" is a compile error.
using Avalonia.Input.Platform;

namespace Excise.App.Services.Host;

/// <summary>
/// The production <see cref="ITextClipboard"/>.
/// </summary>
/// <remarks>
/// This resolves the desktop lifetime's main window directly rather than
/// through <see cref="IWindowHost"/>, and that is deliberate: the pre-#1500
/// code did the same, so honouring <c>MainWindowResolver</c> here would give a
/// real clipboard to tests that set the resolver and copy text
/// (<c>GuiExpectedEffectTests</c>, <c>KeyboardShortcutEffectTests</c> both do).
/// A structural step must not change what those observe. Consolidating the
/// read into <see cref="IWindowHost"/> belongs to whichever step deliberately
/// revisits clipboard ownership (the design's step 9).
/// </remarks>
internal sealed class AvaloniaTextClipboard : ITextClipboard
{
    /// <inheritdoc />
    public async Task<bool> SetTextAsync(string text)
    {
        var topLevel = Application.Current?.ApplicationLifetime is
            IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;

        if (topLevel?.Clipboard == null)
            return false;

        await topLevel.Clipboard.SetTextAsync(text);
        return true;
    }
}
