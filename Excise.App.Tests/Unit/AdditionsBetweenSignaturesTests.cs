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
using Excise.Core.Primitives;
using Excise.Core.Signatures;
using Excise.Core.Writing;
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
        var signed = AddTo(SignedByAnn(), update =>
        {
            update.Document.Catalog["DSS"] = new PdfDictionary { ["Certs"] = new PdfArray() };
            update.Include(update.Document.Catalog);
        });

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
