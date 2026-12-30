using System.Runtime.CompilerServices;

namespace Excise.Core;

/// <summary>
/// Gives a library above Excise.Core the language of Core's texts when the library is loaded. So the app sets the
/// language once at its start, without loading the libraries that it doesn't need yet.
/// </summary>
/// <remarks>Messages.props compiles this file into each of those libraries. Here, Messages is the library's own class.</remarks>
internal static class LanguageOfCore
{
#pragma warning disable CA2255 // The one place that runs before any message is read.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Take() => Messages.Culture = Localization.Messages.Culture;
}
