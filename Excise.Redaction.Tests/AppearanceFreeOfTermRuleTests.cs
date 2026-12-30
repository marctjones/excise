using System.Text;
using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;
using F = Excise.TestSupport.MultiPageWidgetFixtures;

namespace Excise.Redaction.Tests;

/// <summary>
/// #2259: a scrubbed field's appearance is kept only when it is shown not to draw the term, and
/// that check must find the term wherever the redaction's own rule (<see cref="TermMatch"/>) finds
/// it. It compared letters and digits upper-cased, with no accent or case fold, so a field whose
/// <c>/V</c> the redaction cut (<c>Résumé</c> for <c>resume</c>, <c>Straße</c> for
/// <c>strasse</c>) kept an appearance that still drew the word. The fixture is a text field with a
/// WinAnsi Helvetica <c>/DA</c>, no <c>/ToUnicode</c> and no format action, one widget per page.
/// The CLI path and an independent text oracle are in Excise.Cli.Tests (RedactAppearanceTermRuleTests).
/// </summary>
public class AppearanceFreeOfTermRuleTests
{
    private const string Other = "ZEBRAQUILL";

    public static TheoryData<string, string, bool> Cases => new()
    {
        { "Résumé", "resume", false },   // accents folded (the default)
        { "Straße", "strasse", false },  // full case fold: ß is ss
        { "Résumé", "Resume", true },    // case-sensitive, accents still folded
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void ACutValue_ItsAppearanceDrawingTheWord_IsNotKept(string word, string term, bool caseSensitive)
    {
        byte[] saved;
        RedactionReport report;
        using (var document = PdfDocument.Open(F.Build([word, Other], word)))
        {
            report = document.RedactText(term, RedactionOptions.Default with { DrawBox = false, CaseSensitive = caseSensitive });
            report.VerifiedRemovals.Should().BeGreaterThan(0, "the rule matches the drawn word");
            report.Survived.Should().Be(0);
            saved = document.SaveToBytes();
        }

        SavedPdfLeakScanner.FindTerm(saved, word).Should().BeEmpty("no appearance keeps the word the redaction matched");
        using var reopened = PdfDocument.Open(saved);
        (NormalAppearanceText(reopened, 1) ?? "").Should().NotContain(word, "the widget that drew it no longer does");
        NormalAppearanceText(reopened, 2).Should().Contain(Other, "a widget that never drew the word keeps its appearance");
    }

    /// <summary>The rule is the redaction's, not a fold of its own: a case-sensitive redaction of
    /// <c>Resume</c> cuts <c>/V</c>, and a sibling widget drawing <c>RESUME</c> keeps its appearance.
    /// The old comparison folded case regardless and dropped it.</summary>
    [Fact]
    public void CaseSensitive_ASiblingDrawingTheOtherCase_IsKept()
    {
        byte[] saved;
        RedactionReport report;
        using (var document = PdfDocument.Open(F.Build(["Resume", "RESUME"], "Resume")))
        {
            report = document.RedactText("Resume", RedactionOptions.Default with { DrawBox = false, CaseSensitive = true });
            saved = document.SaveToBytes();
        }

        SavedPdfLeakScanner.FindTerm(saved, "Resume").Should().BeEmpty();
        report.Removals.Should().NotContain(r => r.Feature.Contains("redacted form field's widget"));
        using var reopened = PdfDocument.Open(saved);
        NormalAppearanceText(reopened, 2).Should().Contain("(RESUME)");
    }

    /// <summary>Exact accents: <c>resume</c> does not match <c>Résumé</c>, the value is not cut, and
    /// nothing of the field is touched.</summary>
    [Fact]
    public void ExactAccents_ADifferentWord_IsLeftAlone()
    {
        byte[] saved;
        using (var document = PdfDocument.Open(F.Build(["Résumé", Other], "Résumé")))
        {
            document.RedactText("resume", RedactionOptions.Default with { DrawBox = false, IgnoreAccents = false });
            saved = document.SaveToBytes();
        }

        using var reopened = PdfDocument.Open(saved);
        NormalAppearanceText(reopened, 1).Should().Contain("R\u00e9sum\u00e9");
    }

    private static string? NormalAppearanceText(PdfDocument document, int page)
    {
        var widget = document.GetPage(1).GetFormFields().Single(f => f.FullName == F.FieldName)
            .WidgetDictionaries[page - 1];
        if (document.Resolve(widget.GetOptional("AP") ?? Excise.Objects.Primitives.PdfNull.Instance)
                is not Excise.Objects.Primitives.PdfDictionary ap
            || document.Resolve(ap.GetOptional("N") ?? Excise.Objects.Primitives.PdfNull.Instance)
                is not Excise.Objects.Primitives.PdfStream normal)
            return null;
        return Encoding.Latin1.GetString(normal.DecodedData);
    }
}
