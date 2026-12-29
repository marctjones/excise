using System.Globalization;
using System.Runtime.CompilerServices;

namespace Excise.Core.Localization;

/// <summary>
/// Puts values into <see cref="Messages"/>, the engine's texts that a person reads. They are English for a
/// program that uses the library, whatever the computer's language; only the app asks for a translation.
/// </summary>
internal static class MessageText
{
#pragma warning disable CA2255 // The one place that runs before any message is read.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void StartInEnglish() => Messages.Culture = CultureInfo.InvariantCulture;

    internal static string Format(string format, params ReadOnlySpan<object?> args) =>
        string.Format(CultureInfo.CurrentCulture, format, args);

    /// <summary>The text for a count: <c>Name_One</c> or <c>Name_Other</c>, or another form a language has.</summary>
    /// <param name="otherName"><c>nameof(Messages.Name_Other)</c>, the form every language has.</param>
    /// <param name="count">Decides the form, and is the text's <c>{0}</c>.</param>
    /// <param name="args">The rest of the values, from <c>{1}</c>.</param>
    internal static string Plural(string otherName, int count, params ReadOnlySpan<object?> args) => Format(
        PluralForms.Find(Messages.ResourceManager, Messages.Culture ?? CultureInfo.InvariantCulture, otherName, count), [count, .. args]);
}
