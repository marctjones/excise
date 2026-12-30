using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Excise.Core.Writing;
using Excise.Forms;
using Excise.Objects.Primitives;
using Excise.Signatures;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// Ann signs, something is added, Bo signs: the notice must not be green, although both signatures are
/// intact and Bo's covers the whole file (#2712). Every certificate here is recognised.
/// </summary>
public sealed class AdditionsBetweenSignaturesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("excise-between-").FullName;
    private readonly X509Certificate2 _ann = TestSigningCertificates.CreateSelfSigned("Ann Lee");
    private readonly X509Certificate2 _bo = TestSigningCertificates.CreateSelfSigned("Bo Chen");

    public void Dispose()
    {
        _ann.Dispose();
        _bo.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void NothingAdded_IsGreen()
    {
        var report = Check(SignedByBo(SignedByAnn()));

        report.Severity.Should().Be(NoticeSeverity.Success);
        report.Title.Should().Be("Signed by 2 people");
    }

    [Fact]
    public void ABoxThatWasThereWhenAnnSigned_IsGreen()
    {
        var signed = SignedByAnn(document =>
            document.AddSignatureField(1, new PdfRectangle(100, 200, 300, 260), "Bo"));

        Check(SignedByBo(signed)).Severity.Should().Be(NoticeSeverity.Success);
    }

    [Fact]
    public void EvidenceForCheckingLater_IsGreen()
    {
        var signed = AddTo(SignedByAnn(), AddEvidence);

        Check(SignedByBo(signed)).Severity.Should().Be(NoticeSeverity.Success);
    }

    [Theory]
    [InlineData("page text")]
    [InlineData("a comment")]
    [InlineData("a page")]
    [InlineData("a script")]
    [InlineData("an unsigned box")]
    public void SomethingAdded_SaysAnnSignedAnEarlierVersion(string what)
    {
        var report = Check(SignedByBo(AddTo(SignedByAnn(), update => Add(update, what))));

        report.Severity.Should().Be(NoticeSeverity.Warning);
        report.Title.Should().Be("Signed by 2 people, added to in between");
        report.Message.Should().Be("Ann Lee signed an earlier version. The file was added to before Bo Chen signed it.");
        report.Signatures.Select(s => s.Finding).Should().Equal(SignatureFinding.AddedToBeforeNext, SignatureFinding.Confirmed);
    }

    [Fact]
    public void ContentThatWasMissingWhenAnnSigned_IsAnAddition()
    {
        // The page already names an object that does not exist yet, so the page itself never changes.
        const int missing = 500;
        var signed = SignedByAnn(document => document.GetPage(1).Dictionary["Contents"] =
            new PdfArray(document.GetPage(1).Dictionary["Contents"], new PdfReference(missing, 0)));
        var bytes = File.ReadAllBytes(signed);
        var text = Encoding.Latin1.GetString(bytes);
        var previous = text[(text.LastIndexOf("startxref", StringComparison.Ordinal) + 9)..].Trim().Split('\n')[0].Trim();
        var root = text[text.LastIndexOf("/Root", StringComparison.Ordinal)..].Split(['/', '>'])[1];
        const string content = "BT ET";
        var added = $"\n{missing} 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n";
        var section = bytes.Length + added.Length;
        added += $"xref\n{missing} 1\n{bytes.Length + 1:D10} 00000 n \ntrailer\n<< /Size {missing + 1} /{root} /Prev {previous} >>\nstartxref\n{section}\n%%EOF\n";
        var path = NewPath();
        File.WriteAllBytes(path, [.. bytes, .. Encoding.Latin1.GetBytes(added)]);

        Check(SignedByBo(path)).Signatures[0].Finding.Should().Be(SignatureFinding.AddedToBeforeNext);
    }

    [Fact]
    public void ANewBoxOnThePage_AsksToCheckWhatItHides()
    {
        var output = NewPath();
        new SignatureApplicationService().SignFile(SignedByAnn(), output, _bo, new SignatureApplicationOptions
        {
            FieldName = "Bo",
            Place = (1, new PdfRectangle(100, 200, 300, 260)),
        });

        var report = Check(output);

        report.Severity.Should().Be(NoticeSeverity.Warning);
        report.Title.Should().Be("Signed by 2 people");
        report.Message.Should().Be("Bo Chen's signature box was added after Ann Lee signed. Check that it hides nothing.");
    }

    [Fact]
    public void AWebsitesCertificate_DoesNotConfirmTheSigner()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=www.example.com", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, critical: false));
        using var website = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var alone = NewPath();
        new SignatureApplicationService().SignFile(Unsigned(), alone, website);
        var second = NewPath();
        new SignatureApplicationService().SignFile(SignedByAnn(), second, website, new SignatureApplicationOptions { FieldName = "Bo" });

        var report = Check(alone, website);
        report.Severity.Should().Be(NoticeSeverity.Warning);
        report.Title.Should().Be("Signed, signer not confirmed");
        report.Message.Should().Be(
            "The file has not changed since signing, but www.example.com's certificate was not issued for signing documents.");

        report = Check(second, website);
        report.Title.Should().Be("Signed, not every signer confirmed");
        report.Message.Should().Be(
            "The file has not changed since the last signature, but www.example.com's certificate was not issued for signing documents.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarksOfSigningSoftware_AreGreen_ButHideNoRealChange(bool isTextAdded)
    {
        // #2718: dates in the properties and on the page, and marks on the box just signed.
        var signed = SignedByAnn(document =>
        {
            document.AddSignatureField(1, new PdfRectangle(100, 200, 300, 260), "Bo");
            document.Catalog["Info"] = document.AddIndirectObject(new PdfDictionary { ["ModDate"] = new PdfString("D:20260101") });
        });
        var path = AddTo(SignedByBo(signed), update =>
        {
            var document = update.Document;
            var box = document.GetAcroForm()!.FindField("Bo")!.RawDictionary;
            box.SetInt("F", 4 | 64 | 128 | 512);
            box.SetInt("CA", 1);
            box.SetInt("NumberOfPage", 1);
            update.Include(box);
            var properties = (PdfDictionary)document.Resolve(document.Catalog["Info"]);
            properties.SetString("ModDate", "D:20260102");
            update.Include(properties);
            var page = document.GetPage(1).Dictionary;
            page.SetString("LastModified", "D:20260102");
            update.Include(page);
            if (isTextAdded)
                Add(update, "page text");
        });

        using var earlier = PdfDocument.Open(signed);
        using var later = PdfDocument.Open(path);
        SignedVersionComparer.Compare(earlier, later, default).Addition.Should().Be(
            isTextAdded ? AdditionBeforeNextSignature.Other : AdditionBeforeNextSignature.None);
    }

    [Fact]
    public void FilledIn_AsTheFirstSignerAllowed_IsGreen_AndSaysWho()
    {
        var report = Check(SignedByBo(AddTo(SignedByAnn(d => AddForm(d, permission: 2)), FillIn)));

        report.Severity.Should().Be(NoticeSeverity.Success);
        report.Title.Should().Be("Signed by 2 people");
        report.Message.Should().Be("Bo Chen filled in 2 fields before signing, as allowed.");
        report.Signatures[0].Sentence.Should().Be("What was signed has not changed. The next signer filled in: Name, Agreed.");
    }

    [Fact]
    public void FilledIn_WithoutAWordFromTheFirstSigner_IsSaidWithoutAWarning()
    {
        var report = Check(SignedByBo(AddTo(SignedByAnn(d => AddForm(d)), FillIn)));

        report.Severity.Should().Be(NoticeSeverity.Informational);
        report.Message.Should().Be(
            "Bo Chen filled in 2 fields after Ann Lee signed. Ann Lee's signature does not say whether that was allowed.");
    }

    [Fact]
    public void EvidenceAfterASignatureThatAllowsNoChanges_IsGreen() =>
        // ISO 32000-2 Table 257: evidence for checking later is no change, whatever the signer allowed.
        Check(AddTo(SignedByAnn(d => AddForm(d, permission: 1)), AddEvidence)).Severity.Should().Be(NoticeSeverity.Success);

    [Theory]
    [InlineData(1, "page text", "Ann Lee allowed no changes after signing, but something was added.")]
    [InlineData(2, "a comment", "Ann Lee allowed only filling in and signing, but something else was added.")]
    [InlineData(2, "answers", null)]
    [InlineData(3, "a comment", null)]
    [InlineData(null, "page text", null)]
    public void AddedAfterTheOnlySignature_SaysWhenAnnHadRuledItOut(int? permission, string what, string? expected)
    {
        // #2714
        var path = AddTo(SignedByAnn(d => AddForm(d, permission)), update =>
        {
            if (what == "answers")
                FillIn(update);
            else
                Add(update, what);
        });

        var report = Check(path);

        report.Title.Should().Be("Signed by Ann Lee, then added to");
        report.Message.Should().Be("Something was added to the file after this signature." + (expected == null ? "" : " " + expected));
    }

    [Theory]
    [InlineData(999)]
    [InlineData(1)]
    public void ASignatureThatCannotBeRead_IsNotNoSignature(int number)
    {
        // #2702: no such object, and one that is no signature. A box with no value is still unsigned.
        var path = Unsigned(document =>
        {
            document.AddSignatureField(1, new PdfRectangle(100, 200, 300, 260), "Empty");
            document.AddSignatureField(1, new PdfRectangle(100, 300, 300, 360), "Damaged").RawDictionary["V"] =
                number == 1 ? document.AddIndirectObject(new PdfString("no signature")) : new PdfReference(number, 0);
        });

        var report = Check(path);

        report.Title.Should().Be("Signature could not be checked");
        report.Message.Should().Be("Excise could not check it: the signature data is damaged.");
        report.Signatures.Should().ContainSingle().Which.Result.SignatureName.Should().Be("Damaged");
    }

    [Theory]
    [InlineData("All", 2)]
    [InlineData("Include", 2)]
    [InlineData("Include", 1)]
    public void FilledIn_ThoughTheFirstSignerLockedIt_IsAWarning(string action, int permission)
    {
        var signed = SignedByAnn(d => AddForm(d, permission, action, "Name"));

        // Excise refuses to sign a file that allows no changes, so this compares without Bo's signature.
        using var earlier = PdfDocument.Open(signed);
        using var later = PdfDocument.Open(AddTo(signed, FillIn));
        SignedVersionComparer.Compare(earlier, later, default).Addition.Should().Be(AdditionBeforeNextSignature.Other);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(2)]
    public void AnAnswerAnnHadSigned_IsNotFilledIn(int? permission)
    {
        var signed = SignedByAnn(d =>
        {
            AddForm(d, permission);
            d.GetAcroForm()!.FindField("Name")!.SetValue("1000");
        });

        var report = Check(SignedByBo(AddTo(signed, FillIn)));

        report.Severity.Should().Be(NoticeSeverity.Warning);
        report.Title.Should().Be("Signed by 2 people, with a changed answer");
        report.Message.Should().Be("Bo Chen changed 1 answer that was there when Ann Lee signed.");
        report.Signatures[0].Sentence.Should().Contain("filled in: Agreed.").And.Contain("changed: Name.");
    }

    [Fact]
    public void AnEmptyFieldThatShowedSomething_IsAChangedAnswer()
    {
        var signed = SignedByAnn(d =>
        {
            AddForm(d, permission: 2);
            var field = d.GetAcroForm()!.FindField("Name")!;
            field.SetValue("1000");
            field.RawDictionary.Remove("V");
        });

        Check(SignedByBo(AddTo(signed, FillIn))).Signatures[0].Finding.Should().Be(SignatureFinding.AnswerChangedByNext);
    }

    [Theory]
    [InlineData("the box moved")]
    [InlineData("only the picture")]
    [InlineData("another picture for the tick")]
    [InlineData("text on the page too")]
    public void MoreThanAnswers_IsStillAnAddition(string what)
    {
        var signed = AddTo(SignedByAnn(d => AddForm(d, permission: 2)), update =>
        {
            var form = update.Document.GetAcroForm()!;
            var name = form.FindField("Name")!.RawDictionary;
            var agreed = form.FindField("Agreed")!.RawDictionary;
            if (what != "only the picture")
                FillIn(update);
            switch (what)
            {
                case "the box moved":
                    name["Rect"] = PdfArray.FromRectangle(0, 0, 600, 700);
                    break;
                case "only the picture":
                    name["AP"] = new PdfDictionary { ["N"] = update.Document.AddIndirectObject(new PdfStream(Encoding.ASCII.GetBytes("0 0 9 9 re f"))) };
                    break;
                case "another picture for the tick":
                    agreed["AP"] = new PdfDictionary();
                    break;
                default:
                    Add(update, "page text");
                    break;
            }
            update.Include(name);
            update.Include(agreed);
        });

        Check(SignedByBo(signed)).Signatures[0].Finding.Should().Be(SignatureFinding.AddedToBeforeNext);
    }

    [Fact]
    public void AFieldWithSeveralBoxes_CountsOnce()
    {
        var signed = SignedByAnn(document =>
        {
            AddForm(document, permission: 2);
            // One field, two boxes: the field's own dictionary moves its box into kids.
            var field = document.GetAcroForm()!.FindField("Name")!.RawDictionary;
            var kids = new PdfArray();
            foreach (var bottom in new[] { 400, 450 })
            {
                var box = new PdfDictionary { ["Rect"] = PdfArray.FromRectangle(100, bottom, 300, bottom + 20) };
                box.SetName("Type", "Annot");
                box.SetName("Subtype", "Widget");
                box["Parent"] = document.GetPage(1).Dictionary["Annots"] is var list
                    ? ((PdfArray)document.Resolve(list)).First(a => ReferenceEquals(document.Resolve(a), field)) : null!;
                kids.Add(document.AddIndirectObject(box));
            }
            foreach (var key in new[] { "Rect", "Subtype", "Type", "AP" })
                field.Remove(key);
            field["Kids"] = kids;
            var annotations = (PdfArray)document.Resolve(document.GetPage(1).Dictionary["Annots"]);
            document.GetPage(1).Dictionary["Annots"] = new PdfArray(
                [.. annotations.Where(a => !ReferenceEquals(document.Resolve(a), field)), .. kids]);
        });

        var report = Check(SignedByBo(AddTo(signed, FillIn)));

        report.Message.Should().Be("Bo Chen filled in 2 fields before signing, as allowed.");
    }

    private static void AddForm(PdfDocument document, int? permission = null, string action = "Include", params string[] locked)
    {
        document.AddTextField(1, new PdfRectangle(100, 500, 300, 520), "Name");
        document.AddCheckBox(1, new PdfRectangle(100, 530, 115, 545), "Agreed");
        document.AddSignatureField(1, new PdfRectangle(100, 200, 300, 260), "Bo");
        var ann = document.AddSignatureField(1, new PdfRectangle(100, 300, 300, 360), "Ann").RawDictionary;
        if (permission is not { } p)
            return;
        var fieldLock = new PdfDictionary { ["Fields"] = new PdfArray(locked.Select(n => (PdfObject)new PdfString(n)).ToArray()) };
        fieldLock.SetName("Type", "SigFieldLock");
        fieldLock.SetName("Action", action);
        fieldLock.SetInt("P", p);
        ann["Lock"] = fieldLock;
    }

    /// <summary>Fill in both fields the way any program may, whatever the signer allowed.</summary>
    private static void FillIn(PdfIncrementalUpdate update)
    {
        foreach (var (name, value) in new[] { ("Name", "9000"), ("Agreed", "Yes") })
        {
            var field = update.Document.GetAcroForm()!.FindField(name)!;
            field.RestoreValue(value);
            update.Include(field.RawDictionary);
            foreach (var box in field.WidgetDictionaries)
                update.Include(box);
        }
    }

    private static void AddEvidence(PdfIncrementalUpdate update)
    {
        update.Document.Catalog["DSS"] = new PdfDictionary { ["Certs"] = new PdfArray() };
        update.Include(update.Document.Catalog);
    }

    private static void Add(PdfIncrementalUpdate update, string what)
    {
        var document = update.Document;
        var page = document.GetPage(1).Dictionary;
        switch (what)
        {
            case "page text":
                page["Contents"] = document.AddIndirectObject(new PdfStream(Encoding.ASCII.GetBytes("BT ET")));
                update.Include(page);
                break;
            case "a comment":
            case "an unsigned box":
                var annotation = new PdfDictionary { ["Rect"] = PdfArray.FromRectangle(100, 100, 200, 200) };
                annotation.SetName("Subtype", what == "a comment" ? "FreeText" : "Widget");
                if (what != "a comment")
                    annotation.SetName("FT", "Sig");
                var annotations = document.Resolve(page.GetOptional("Annots") ?? new PdfArray()) as PdfArray;
                page["Annots"] = new PdfArray([.. annotations!, document.AddIndirectObject(annotation)]);
                update.Include(page);
                break;
            case "a page":
                var pages = (PdfDictionary)document.Resolve(document.Catalog["Pages"]);
                var kids = (PdfArray)document.Resolve(pages["Kids"]);
                pages["Kids"] = new PdfArray([.. kids, kids[0]]);
                pages.SetInt("Count", kids.Count + 1);
                update.Include(pages);
                break;
            default:
                var script = new PdfDictionary();
                script.SetName("S", "JavaScript");
                script.SetString("JS", "1");
                document.Catalog["OpenAction"] = script;
                update.Include(document.Catalog);
                break;
        }
    }

    private string NewPath() => Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".pdf");

    private string Unsigned(Action<PdfDocument>? prepare = null)
    {
        var path = NewPath();
        TestPdfGenerator.CreateSimpleTextPdf(path, "A contract");
        if (prepare == null)
            return path;
        using var document = PdfDocument.Open(File.ReadAllBytes(path));
        prepare(document);
        File.WriteAllBytes(path, document.SaveToBytes());
        return path;
    }

    private string SignedByAnn(Action<PdfDocument>? prepare = null)
    {
        var path = NewPath();
        new SignatureApplicationService().SignFile(Unsigned(prepare), path, _ann, new SignatureApplicationOptions { FieldName = "Ann" });
        return path;
    }

    private string SignedByBo(string signed)
    {
        var path = NewPath();
        new SignatureApplicationService().SignFile(signed, path, _bo, new SignatureApplicationOptions { FieldName = "Bo" });
        return path;
    }

    private string AddTo(string signed, Action<PdfIncrementalUpdate> change)
    {
        var path = NewPath();
        using var update = PdfIncrementalUpdate.Open(File.OpenRead(signed));
        change(update);
        using var file = File.Create(path);
        update.WriteTo(file);
        return path;
    }

    private SignatureReport Check(string path, params X509Certificate2[] alsoRecognised) => new(
        new SignatureVerificationService(trustEvaluator: new SignatureTrustEvaluator([_ann, _bo, .. alsoRecognised])).VerifySignatures(path));
}
