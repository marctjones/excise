using System.Threading.Tasks;

namespace Excise.App.Services.Host;

/// <summary>
/// The production <see cref="ITextClipboard"/>.
/// </summary>
/// <remarks>
/// This goes to <see cref="MainTopLevel"/> directly rather than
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
    public async Task<bool> SetTextAsync(CopiedText text)
    {
        if (MainTopLevel.Current?.Clipboard is not { } clipboard)
            return false;

#pragma warning disable CA2000 // the clipboard owns it from here
        await clipboard.SetDataAsync(text.ToDataTransfer());
#pragma warning restore CA2000
        return true;
    }
}
