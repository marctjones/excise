using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Document.Signing;
using Excise.Forms;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Core.Tests.Signatures;

/// <summary>What the signatures in a file allow after them (#2560, #2593; ISO 32000-2 §12.8.2).</summary>
public class SigningRulesTests
{
    [Fact]
    public void AnUnsignedFile_AllowsANewField()
    {
        using var document = Form();

        var rules = SigningRules.For(document);

        rules.Refusal.Should().BeNull();
        rules.Signers.Should().BeEmpty();
        rules.NewFieldName.Should().Be("Signature1");
    }

    [Fact]
    public void ANewField_GetsAFreeName()
    {
        using var document = Form("Signature1", "Signature2");
        Sign(document, "Signature1");

        var rules = SigningRules.For(document);

        rules.NewFieldName.Should().Be("Signature3");
        rules.EmptyFields.Should().Equal("Signature2");
        rules.Signers.Should().Equal("Ann Lee");
    }

    [Fact]
    public void ALockedFile_CannotBeSignedOrFilledIn()
    {
        using var document = Form("Signature1", "Second");
        Sign(document, "Signature1", DocMdp(1));

        var rules = SigningRules.For(document);

        rules.Refusal.Should().Be("Ann Lee locked this file when signing. Nobody can add a signature.");
        rules.RefusalToSign("Second").Should().Be(rules.Refusal);
        rules.RefusalToFill("Name").Should().Be("Ann Lee locked this file when signing.");
        rules.EmptyFields.Should().BeEmpty();
        rules.NewFieldName.Should().BeNull();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(null)]
    public void ACertifiedForm_CanBeSignedOnlyInAnEmptyField(int? permission)
    {
        using var document = Form("Signature1", "Second");
        Sign(document, "Signature1", DocMdp(permission));

        var rules = SigningRules.For(document);

        rules.Refusal.Should().BeNull();
        rules.RefusalToSign("Second").Should().BeNull();
        rules.RefusalToSign("Another").Should().Contain("Ann Lee allowed no new signature fields");
        rules.RefusalToFill("Name").Should().BeNull("filling in is allowed");
        rules.NewFieldName.Should().BeNull();
    }

    [Fact]
    public void ACertifiedFileWithNoEmptyField_CannotBeSigned()
    {
        using var document = Form("Signature1");
        Sign(document, "Signature1", DocMdp(2));

        SigningRules.For(document).Refusal
            .Should().Be("This file has no empty signature field, and Ann Lee allowed no new ones.");
    }

    [Fact]
    public void TheCertificationNamedOnlyByThePermissions_Counts()
    {
        using var document = Form();
        document.Catalog["Perms"] = new PdfDictionary { ["DocMDP"] = Signature(DocMdp(1)) };

        SigningRules.For(document).Refusal.Should().StartWith("Ann Lee locked this file");
    }

    [Fact]
    public void TheStrictestSignatureWins()
    {
        using var document = Form("First", "Second", "Third");
        Sign(document, "First", DocMdp(3));
        Sign(document, "Second", DocMdp(1), signer: "Bo Ek");

        SigningRules.For(document).Refusal.Should().StartWith("Bo Ek locked this file");
    }

    [Theory]
    [InlineData("All", "Second", true)]
    [InlineData("Include", "Second", true)]
    [InlineData("Include", "Other", false)]
    [InlineData("Exclude", "Second", false)]
    [InlineData("Exclude", "Other", true)]
    public void AFieldLock_KeepsItsFieldsAsTheyAre(string action, string named, bool isLocked)
    {
        using var document = Form("First", "Second");
        Sign(document, "First");
        Field(document, "First")["Lock"] = Lock(action, named);

        var rules = SigningRules.For(document);

        rules.EmptyFields.Should().HaveCount(isLocked ? 0 : 1);
        (rules.RefusalToFill("Second") != null).Should().Be(isLocked);
        (rules.NewFieldName == null).Should().Be(action != "Include", "All and Exclude lock the names nobody listed");
    }

    [Fact]
    public void AFieldLock_OnAnEmptyField_HasNoEffectYet()
    {
        using var document = Form("First", "Second");
        Field(document, "First")["Lock"] = Lock("All");

        SigningRules.For(document).EmptyFields.Should().Equal("First", "Second");
    }

    [Fact]
    public void AFieldLock_CoversTheFieldsBelowTheNamedOne()
    {
        using var document = Form("First");
        Sign(document, "First", new PdfDictionary
        {
            ["TransformMethod"] = new PdfName("FieldMDP"),
            ["TransformParams"] = Lock("Include", "address"),
        });

        var rules = SigningRules.For(document);

        rules.RefusalToFill("address.street").Should().Be("Ann Lee locked this field when signing.");
        rules.RefusalToFill("addressee").Should().BeNull();
    }

    [Fact]
    public void ASignerWithoutAName_IsSomeone()
    {
        using var document = Form("First");
        Sign(document, "First", DocMdp(1), signer: null);

        SigningRules.For(document).Refusal.Should().StartWith("Someone locked this file");
    }

    private static PdfDocument Form(params string[] signatureFields)
    {
        var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();
        document.AddTextField(1, new PdfRectangle(100, 500, 300, 520), "Name");
        foreach (var name in signatureFields)
            document.AddSignatureField(1, new PdfRectangle(100, 100, 300, 160), name);
        return document;
    }

    private static PdfDictionary Field(PdfDocument document, string name) =>
        document.GetAcroForm()!.FindField(name)!.RawDictionary;

    private static void Sign(PdfDocument document, string field, PdfDictionary? reference = null, string? signer = "Ann Lee") =>
        Field(document, field)["V"] = Signature(reference, signer);

    private static PdfDictionary Signature(PdfDictionary? reference, string? signer = "Ann Lee")
    {
        var signature = new PdfDictionary { ["Type"] = new PdfName("Sig") };
        if (signer != null)
            signature.SetString("Name", signer);
        if (reference != null)
            signature["Reference"] = new PdfArray(reference);
        return signature;
    }

    private static PdfDictionary DocMdp(int? permission)
    {
        var parameters = new PdfDictionary { ["Type"] = new PdfName("TransformParams") };
        if (permission is { } p)
            parameters.SetInt("P", p);
        return new PdfDictionary { ["TransformMethod"] = new PdfName("DocMDP"), ["TransformParams"] = parameters };
    }

    private static PdfDictionary Lock(string action, params string[] fields)
    {
        var names = new PdfArray();
        foreach (var field in fields)
            names.Add((PdfObject)new PdfString(field));
        return new PdfDictionary { ["Action"] = new PdfName(action), ["Fields"] = names };
    }
}
