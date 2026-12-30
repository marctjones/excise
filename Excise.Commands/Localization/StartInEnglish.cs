using System.Globalization;
using System.Runtime.CompilerServices;

namespace Excise.Core.Localization;

/// <summary>Makes the texts of the commands English, whatever the computer's language. Only the app asks for a translation.</summary>
internal static class StartInEnglish
{
#pragma warning disable CA2255 // The one place that runs before any message is read.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Start() => CommandsMessages.Culture = CultureInfo.InvariantCulture;
}
