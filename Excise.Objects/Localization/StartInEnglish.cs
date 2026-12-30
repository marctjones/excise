using System.Globalization;
using System.Runtime.CompilerServices;

namespace Excise.Objects.Localization;

/// <summary>
/// Makes the texts of a library English, whatever the computer's language. Only the app asks for a translation, and
/// sets the language of each library itself: in the published app this runs in all of them before the app's first line.
/// </summary>
/// <remarks>Messages.props compiles this file into each library that has texts. Messages is that library's own class.</remarks>
internal static class StartInEnglish
{
#pragma warning disable CA2255 // The one place that runs before any message is read.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Start() => Messages.Culture = CultureInfo.InvariantCulture;
}
