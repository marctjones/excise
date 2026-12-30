using System;
using System.Collections.Generic;
using System.Globalization;
using Excise.Assembly.Localization;
using Excise.Attachments.Localization;
using Excise.Commands.Localization;
using Excise.Core.Localization;
using Excise.Forms.Localization;
using Excise.HiddenContent.Localization;
using Excise.Interchange.Localization;
using Excise.Objects.Localization;
using Excise.Redaction.Localization;
using Excise.Safety.Localization;
using Excise.Signatures.Localization;
using Excise.Xfa.Localization;

namespace Excise.App.Localization;

/// <summary>The language of the interface (#2947). The names are what window.json holds.</summary>
internal enum InterfaceLanguage
{
    /// <summary>The computer's language, or English where there is no translation of it.</summary>
    Computer,
    English,
    French,
    German,
    Spanish,
    Italian,
    BrazilianPortuguese,
}

internal static class InterfaceLanguages
{
    /// <summary>
    /// The culture whose texts each language reads, which is also the name its .resx file has. "pt" and not "pt-BR", so that a
    /// computer set to Portugal's Portuguese gets the Brazilian texts instead of English.
    /// </summary>
    private static readonly Dictionary<InterfaceLanguage, string> Cultures = new()
    {
        [InterfaceLanguage.English] = "en",
        [InterfaceLanguage.French] = "fr",
        [InterfaceLanguage.German] = "de",
        [InterfaceLanguage.Spanish] = "es",
        [InterfaceLanguage.Italian] = "it",
        [InterfaceLanguage.BrazilianPortuguese] = "pt",
    };

    /// <summary>Whether the interface is in another language than the user guide, which is in English only.</summary>
    internal static bool IsTranslated => Strings.Culture is { TwoLetterISOLanguageName: not "en" and not "iv" };

    /// <summary>
    /// Sets the language for the whole run, before anything reads a text: menus, commands and open windows
    /// keep the texts they were made with, so a new choice waits for the next start.
    /// </summary>
    internal static void Start(string saved)
    {
        _ = Enum.TryParse<InterfaceLanguage>(saved, out var chosen);
        var (texts, numbers) = Resolve(chosen, CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture);
        SetTexts(texts);
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = texts;
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = numbers;
    }

    /// <summary>Sets the language of the app's own texts and of those of each library that has some.</summary>
    internal static void SetTexts(CultureInfo texts)
    {
        Strings.Culture = Messages.Culture = CommandsMessages.Culture = texts;
        ObjectsMessages.Culture = XfaMessages.Culture = texts;
        FormsMessages.Culture = AttachmentsMessages.Culture = texts;
        AssemblyMessages.Culture = HiddenContentMessages.Culture = InterchangeMessages.Culture = texts;
        RedactionMessages.Culture = SafetyMessages.Culture = SignaturesMessages.Culture = texts;
    }

    /// <summary>
    /// The culture for the texts, and the one for numbers and dates. The computer's own region decides the second as long
    /// as it speaks the language on screen: Mexico writes 1.5 and Spain 1,5.
    /// </summary>
    internal static (CultureInfo Texts, CultureInfo Numbers) Resolve(InterfaceLanguage chosen, CultureInfo ui, CultureInfo region)
    {
        if (!Cultures.TryGetValue(chosen, out var name))
            return (Cultures.ContainsValue(ui.TwoLetterISOLanguageName) ? ui : CultureInfo.GetCultureInfo("en"), region);
        var language = CultureInfo.GetCultureInfo(name);
        return (language, region.TwoLetterISOLanguageName == name ? region : CultureInfo.CreateSpecificCulture(name));
    }
}
