using System.Threading.Tasks;

namespace Excise.App.Services.Host;

/// <summary>
/// The OS clipboard as a dependency (#1500 step 1), so the view model stops
/// reaching through <c>Application.Current.ApplicationLifetime</c> for a
/// <c>TopLevel</c> just to copy a string.
/// </summary>
/// <remarks>
/// Named <c>ITextClipboard</c>, not <c>IClipboard</c> as the design doc calls
/// it: <c>Avalonia.Input.Platform.IClipboard</c> already exists, and a
/// same-named interface inside an Avalonia app is a trap for the next reader —
/// whichever of the two a file's <c>using</c>s happened to import would win
/// silently. The narrower name is also the honest one, since this puts text on
/// the clipboard and nothing else.
/// </remarks>
internal interface ITextClipboard
{
    /// <summary>
    /// Puts <paramref name="text"/>, with its formatting if it has any, on the OS clipboard. Returns false when no
    /// clipboard is available — the caller decides what that means, which is
    /// how the view model keeps its "recorded in history only" branch.
    /// </summary>
    Task<bool> SetTextAsync(CopiedText text);

    /// <summary>
    /// Publishes the current selection to the Linux PRIMARY selection (#2391), so a middle-click
    /// in another app pastes it. The text is produced only when another app asks. A no-op on
    /// Windows and macOS.
    /// </summary>
    Task PublishPrimaryTextAsync(Func<string> text);
}
