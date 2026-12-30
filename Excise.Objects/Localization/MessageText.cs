using System.Globalization;
using System.Resources;

namespace Excise.Objects.Localization;

/// <summary>
/// Puts values into the texts that a person reads: those of this library and of the ones above it. The language
/// of this library's texts holds for all of them.
/// </summary>
internal static class MessageText
{
    internal static string Format(string format, params ReadOnlySpan<object?> args) =>
        string.Format(CultureInfo.CurrentCulture, format, args);

    /// <summary>The text for a count: <c>Name_One</c> or <c>Name_Other</c>, or another form a language has.</summary>
    /// <param name="texts"><c>Messages.ResourceManager</c> of the library that has the text.</param>
    /// <param name="otherName"><c>nameof(Messages.Name_Other)</c>, the form every language has.</param>
    /// <param name="count">Decides the form, and is the text's <c>{0}</c>.</param>
    /// <param name="args">The rest of the values, from <c>{1}</c>.</param>
    internal static string Plural(ResourceManager texts, string otherName, int count, params ReadOnlySpan<object?> args) => Format(
        PluralForms.Find(texts, Messages.Culture ?? CultureInfo.InvariantCulture, otherName, count), [count, .. args]);
}
