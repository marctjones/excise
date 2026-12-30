using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Xfa;
using Excise.TestSupport;

namespace Excise.Core.Tests.Xfa;

/// <summary>
/// #2277: an XFA field stores 4321.5 and draws $4,321.50. Redacting either must leave no stored copy, and
/// redacting the stored one must not read clean while the page still shows the other.
/// </summary>
public class XfaStoredValueRedactionTests
{
    private const string Stored = "4321.5";
    private const string Shown = "4,321.50";

    private static PdfDocument LaidOut(bool reopened)
    {
        var document = PdfDocument.Open(XfaTestForms.BuildPdf(
            XfaTestForms.Template(
                "<field name=\"Amount\" x=\"1in\" y=\"1in\" w=\"4in\" h=\"0.4in\"><ui><numericEdit/></ui>"
                + "<format><picture>num{$z,zz9.99}</picture></format></field>"
                + "<field name=\"City\" x=\"1in\" y=\"5in\" w=\"4in\" h=\"0.4in\"><ui><textEdit/></ui></field>",
                layout: "position"),
            XfaTestForms.Data($"<Amount>{Stored}</Amount><City>Springfield</City>")));
        document.ApplyXfaLayout(new XfaLayoutOptions(), TestContext.Current.CancellationToken).Status.Should().Be(XfaLayoutStatus.LaidOut);
        if (!reopened)
            return document;
        using (document)
            return PdfDocument.Open(document.SaveToBytes());
    }

    private static bool SaysStillShown(RedactionReport report, string field) =>
        report.Carriers.Any(c => c.Carrier.Contains(field) && c.RefusedReason?.Contains("written another way") == true);

    [Fact]
    public void PositiveControl_TheStoredAndTheShownValueAreBothInTheFile()
    {
        using var document = LaidOut(reopened: false);
        var saved = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, Stored).Should().NotBeEmpty();
        MutoolTextOracle.ExtractAllPages(saved).Should().Contain(Shown).And.NotContain(Stored);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RedactingTheShownText_LeavesNeitherForm(bool reopened)
    {
        using var document = LaidOut(reopened);
        var report = document.RedactText(Shown, RedactionOptions.Default);

        var saved = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, Stored).Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, Shown).Should().BeEmpty();
        MutoolTextOracle.ExtractAllPages(saved).Should().NotContain("321").And.Contain("Springfield");
        SaysStillShown(report, "Amount").Should().BeFalse();
        document.XfaFillSession.Should().BeNull("the session holds every value of the removed form");
    }

    /// <summary>The second case redacts another term first: that removes the XFA form, and with it the stored value.</summary>
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "Springfield")]
    public void RedactingTheStoredText_SaysThatThePageStillShowsTheValue(bool reopened, string? before)
    {
        using var document = LaidOut(reopened);
        if (before != null)
            SaysStillShown(document.RedactText(before, RedactionOptions.Default), "Amount").Should().BeFalse();
        var report = document.RedactText(Stored, RedactionOptions.Default);

        var saved = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, Stored).Should().BeEmpty();
        MutoolTextOracle.ExtractAllPages(saved).Should().Contain(Shown, "fixture sanity: the page keeps the drawn form");
        report.IsCleanSuccess.Should().BeFalse();
        SaysStillShown(report, "Amount").Should().BeTrue();
        report.Carriers.Should().NotContain(c => c.ToString().Contains(Shown), "a report is kept beside the redacted file");

        document.RedactText(Shown, RedactionOptions.Default);
        MutoolTextOracle.ExtractAllPages(document.SaveToBytes()).Should().NotContain("321");
        SaysStillShown(document.RedactText(Stored, RedactionOptions.Default), "Amount").Should().BeFalse("the page shows it no more");
    }

    /// <summary>The hash of the form data lets a guess at a removed value be checked.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheHashOfTheFormData_IsRemovedAndReported(bool byArea)
    {
        using var document = LaidOut(reopened: false);
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "XfaDatasetsHash").Should().NotBeEmpty("fixture sanity");

        if (byArea)
            document.GetPage(1).RedactArea(new PdfRectangle(60, 600, 400, 740), RedactionOptions.Default);
        else
            document.RedactText(Shown, RedactionOptions.Default with { RemovePieceInfo = false })
                .Carriers.Should().Contain(c => c.Carrier.StartsWith("hash of the XFA form data"));

        document.RedactionLedger.XfaRemovals.Should().ContainSingle(r => r.StartsWith("hash of the XFA form data"));
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "XfaDatasetsHash").Should().BeEmpty();
    }
}
