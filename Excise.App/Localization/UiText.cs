using System;
using System.Collections.Generic;
using System.Globalization;
using Excise.Objects.Localization;

namespace Excise.App.Localization;

/// <summary>
/// Puts values into the interface's texts (<see cref="Strings"/>). A sentence is one text with places for
/// its values, never pieces joined here: another language orders them differently.
/// </summary>
internal static class UiText
{
    /// <summary>The text with its values, numbers and dates written as the reader's language writes them.</summary>
    public static string Format(string format, params ReadOnlySpan<object?> args) =>
        string.Format(CultureInfo.CurrentCulture, format, args);

    /// <summary>
    /// The text for a count. It has a form for each case of the language: <c>Name_One</c> and <c>Name_Other</c>
    /// in English, and also <c>_Zero</c>, <c>_Two</c>, <c>_Few</c> or <c>_Many</c> where a language needs them.
    /// </summary>
    /// <param name="otherName"><c>nameof(Strings.Name_Other)</c>, the form every language has.</param>
    /// <param name="count">Decides the form, and is the text's <c>{0}</c>.</param>
    /// <param name="args">The rest of the values, from <c>{1}</c>.</param>
    public static string Plural(string otherName, int count, params ReadOnlySpan<object?> args) => Format(
        PluralForms.Find(Strings.ResourceManager, Strings.Culture ?? CultureInfo.CurrentUICulture, otherName, count), [count, .. args]);

    /// <summary>"a", "a and b", "a, b and c"; empty for none.</summary>
    public static string List(IReadOnlyList<string> items)
    {
        if (items.Count < 2)
            return string.Concat(items);
        var last = items.Count - 1;
        var before = new string[last];
        for (var i = 0; i < last; i++)
            before[i] = items[i];
        return Format(Strings.List_LastTwo, string.Join(Strings.List_Separator, before), items[last]);
    }

    /// <summary>Whether <paramref name="text"/> was made from <paramref name="format"/>, judged by how it begins.</summary>
    public static bool IsLike(string text, string format) =>
        text.StartsWith(format[..format.IndexOf('{', StringComparison.Ordinal)], StringComparison.Ordinal);
}
