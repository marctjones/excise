using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Resources;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using AwesomeAssertions;
using Excise.App.Localization;
using Excise.App.Tests.Utilities;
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
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>#2947 to #2952: the interface's languages, and the texts each has.</summary>
[Collection("AvaloniaTests")]
public partial class InterfaceLanguageTests
{
    [Theory]
    // The computer's language, where there is a translation of it.
    [InlineData(nameof(InterfaceLanguage.Computer), "fr-CA", "fr-CA", "fr-CA", "fr-CA")]
    [InlineData(nameof(InterfaceLanguage.Computer), "pt-PT", "pt-PT", "pt-PT", "pt-PT")]
    [InlineData(nameof(InterfaceLanguage.Computer), "pl-PL", "pl-PL", "en", "pl-PL")]
    // A language somebody picked. The region stays the computer's where it speaks that language.
    [InlineData(nameof(InterfaceLanguage.English), "de-DE", "de-DE", "en", "en-US")]
    [InlineData(nameof(InterfaceLanguage.English), "de-DE", "en-GB", "en", "en-GB")]
    [InlineData(nameof(InterfaceLanguage.Spanish), "en-US", "es-MX", "es", "es-MX")]
    [InlineData(nameof(InterfaceLanguage.BrazilianPortuguese), "en-US", "en-US", "pt", "pt-BR")]
    public void ALanguage_DecidesTheTextsAndTheNumbers(string chosen, string ui, string region, string texts, string numbers)
    {
        var resolved = InterfaceLanguages.Resolve(System.Enum.Parse<InterfaceLanguage>(chosen), CultureInfo.GetCultureInfo(ui), CultureInfo.GetCultureInfo(region));

        resolved.Texts.Name.Should().Be(texts);
        resolved.Numbers.Name.Should().Be(numbers);
    }

    /// <summary>A library that the app forgets shows its texts in English, in the middle of a translated window.</summary>
    [Fact]
    public void TheLanguage_ReachesEveryLibrary()
    {
        var (app, libraries) = (Strings.Culture, Messages.Culture);
        var french = CultureInfo.GetCultureInfo("fr");
        try
        {
            InterfaceLanguages.SetTexts(french);

            // The classes the build makes from the .resx files, found by name so that a new library is not left out.
            var classes = new[] { typeof(Strings).Assembly }
                .Concat(typeof(Strings).Assembly.GetReferencedAssemblies().Where(name => name.Name!.StartsWith("Excise.", System.StringComparison.Ordinal)).Select(System.Reflection.Assembly.Load))
                .SelectMany(assembly => assembly.GetTypes())
                .Where(type => (type.Name == nameof(Strings) || type.Name.EndsWith("Messages", System.StringComparison.Ordinal)) && type.GetProperty("ResourceManager", All) != null)
                .ToList();
            classes.Should().HaveCount(AllTexts().Length);
            classes.Where(type => !french.Equals(type.GetProperty("Culture", All)!.GetValue(null))).Should().BeEmpty();
        }
        finally
        {
            InterfaceLanguages.SetTexts(libraries!);
            Strings.Culture = app;
        }
    }

    private const System.Reflection.BindingFlags All =
        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

    [Theory]
    [InlineData("fr")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("it")]
    [InlineData("pt")]
    public void ATranslation_HasTheTextsAndPlacesOfTheEnglish(string language)
    {
        var wrong = new List<string>();
        foreach (var manager in AllTexts())
        {
            var english = Texts(manager, CultureInfo.InvariantCulture);
            var translated = Texts(manager, CultureInfo.GetCultureInfo(language));
            translated.Should().NotBeEmpty();
            wrong.AddRange(translated.Keys.Except(english.Keys).Select(key => $"{key} is not an English text"));
            foreach (var (key, text) in translated)
            {
                if (!english.TryGetValue(key, out var original))
                    continue;
                // "One page" may leave the number out, and may also keep it where English doesn't.
                var isOne = key.EndsWith("_One", System.StringComparison.Ordinal);
                var allowed = Places(isOne ? english[key[..^3] + "Other"] : original);
                if (!Places(text).IsSubsetOf(allowed) || (!isOne && !Places(text).SetEquals(allowed)))
                    wrong.Add($"{key}: {text}");
            }
        }

        wrong.Should().BeEmpty();
    }

    /// <summary>A name that Avalonia no longer has would leave its text in English without a word.</summary>
    [FixedAvaloniaFact]
    public void TheToolkitsTexts_AreTheOnesAvaloniaHas()
    {
        foreach (var (key, text) in ToolkitTexts.Texts())
        {
            Application.Current!.TryGetResource(key, null, out var original).Should().BeTrue(key);
            Places((string)original!).Should().BeEquivalentTo(Places(text), key);
        }
    }

    private static ResourceManager[] AllTexts() =>
    [
        Strings.ResourceManager, Messages.ResourceManager, CommandsMessages.ResourceManager, ObjectsMessages.ResourceManager, XfaMessages.ResourceManager,
        FormsMessages.ResourceManager, AttachmentsMessages.ResourceManager,
        HiddenContentMessages.ResourceManager, InterchangeMessages.ResourceManager, RedactionMessages.ResourceManager,
        SafetyMessages.ResourceManager, SignaturesMessages.ResourceManager, AssemblyMessages.ResourceManager,
    ];

    private static Dictionary<string, string> Texts(ResourceManager manager, CultureInfo culture) =>
        manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!
            .Cast<DictionaryEntry>().ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!);

    private static HashSet<string> Places(string text) =>
        Place().Matches(text.Replace("{{", "", System.StringComparison.Ordinal)).Select(match => match.Groups[1].Value).ToHashSet();

    [GeneratedRegex(@"\{(\d+)[^}]*\}")]
    private static partial Regex Place();
}
