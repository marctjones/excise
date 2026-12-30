using System.Globalization;
using System.Resources;

namespace Excise.Objects.Localization;

/// <summary>
/// Which form of a text a count takes, by the Unicode CLDR rules for whole numbers. A language that is not
/// here has English's two forms; add its rule with its translation.
/// </summary>
internal static class PluralForms
{
    /// <summary>The ending of the form every language has.</summary>
    private const string Other = "_Other";

    /// <summary>The ending of the name of the text for a count.</summary>
    internal static string For(CultureInfo language, int count) => language.TwoLetterISOLanguageName switch
    {
        "fr" or "pt" => count is 0 or 1 ? "_One" : Other,
        _ => count == 1 ? "_One" : Other,
    };

    /// <summary>The text for a count: the form the language has for it, else its <c>_Other</c>.</summary>
    /// <param name="otherName">The name of the <c>_Other</c> form.</param>
    internal static string Find(ResourceManager texts, CultureInfo language, string otherName, int count) =>
        texts.GetString(otherName[..^Other.Length] + For(language, count), language) ?? texts.GetString(otherName, language)!;
}
