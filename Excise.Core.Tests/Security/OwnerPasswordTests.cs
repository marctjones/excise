using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Parsing;
using Excise.Core.Writing;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Security;

/// <summary>Opening with the owner's password (#2779), and what a save makes of both passwords.</summary>
public class OwnerPasswordTests
{
    private const int Restricted = -3392;

    /// <summary>Files written by qpdf, not by Excise: RC4 with 40 and 128 bits, and AES-256 at R=5 and R=6.</summary>
    [Theory]
    [InlineData(QpdfR2, "user-2")]
    [InlineData(QpdfR3, "user-2")]
    [InlineData(QpdfR5, "h\u00f4tel")]
    [InlineData(QpdfR6, "h\u00f4tel")]
    public void FileFromQpdf_OpensWithEitherPassword(string base64, string userPassword)
    {
        var file = Convert.FromBase64String(base64);

        using var asUser = Open(file, userPassword);
        asUser.Title.Should().Be("secret");
        asUser.OpenedWithOwnerPassword.Should().BeFalse();

        using var asOwner = Open(file, "owner-1");
        asOwner.Title.Should().Be("secret");
        asOwner.OpenedWithOwnerPassword.Should().BeTrue();

        foreach (var wrong in new[] { null, "", "owner-2" })
        {
            var open = () => Open(file, wrong);
            open.Should().Throw<PdfPasswordException>();
        }
    }

    [Theory]
    [InlineData(QpdfR2, "user-2")]
    [InlineData(QpdfR2Restricted, "")]
    [InlineData(QpdfR3, "user-2")]
    [InlineData(QpdfR5, "h\u00f4tel")]
    [InlineData(QpdfR6, "h\u00f4tel")]
    public void SavingAfterOpeningAsOwner_KeepsBothPasswords(string base64, string userPassword)
    {
        using var source = Open(Convert.FromBase64String(base64), "owner-1");

        BothPasswordsOpen(source.SaveToBytes(source.GetReEncryptionOptions("owner-1")), userPassword, "owner-1");
    }

    /// <summary>#2967: the owner's password is not known then, and still has to open the copy.</summary>
    [Theory]
    [InlineData(QpdfR2Restricted, "", 2)]
    [InlineData(QpdfR3, "user-2", 4)]
    [InlineData(QpdfR5, "h\u00f4tel", 5)]
    [InlineData(QpdfR6, "h\u00f4tel", 6)]
    public void SavingAfterOpeningAsUser_KeepsBothPasswords(string base64, string userPassword, int revision)
    {
        using var source = Open(Convert.FromBase64String(base64), userPassword);
        var restrictions = source.Permissions;

        var saved = source.SaveToBytes(source.GetReEncryptionOptions(userPassword));

        BothPasswordsOpen(saved, userPassword, "owner-1");
        using var copy = Open(saved, userPassword);
        copy.Permissions.Should().Be(restrictions);
        QpdfSays(saved, userPassword).Should().Contain($"R = {revision}").And.Contain("Supplied password is user password");
        QpdfSays(saved, "owner-1").Should().Contain("Supplied password is owner password");
    }

    /// <summary>AES-256 for a file that asks for a password is worth more than an owner's password of 40 bits.</summary>
    [Fact]
    public void ShortRc4KeyWithAPassword_GetsAes256AndLosesTheOwners()
    {
        using var source = Open(Convert.FromBase64String(QpdfR2), "user-2");

        var saved = source.SaveToBytes(source.GetReEncryptionOptions("user-2"));

        QpdfSays(saved, "user-2").Should().Contain("R = 6");
        var asOwner = () => Open(saved, "owner-1");
        asOwner.Should().Throw<PdfPasswordException>();
    }

    [Fact]
    public void SamePasswordTwice_StillUpgradesRc4()
    {
        using var source = Open(Convert.FromBase64String(QpdfR3), "owner-1");
        using var same = Open(source.SaveToBytes(new PdfEncryptionOptions
        {
            Algorithm = PdfEncryptionAlgorithm.Aes128, UserPassword = "one", OwnerPassword = "one",
        }), "one");

        same.GetReEncryptionOptions("one")!.KeptPasswords.Should().BeNull("nothing would be lost");
    }

    /// <summary>What qpdf, which has its own cryptography, says of a file opened with a password.</summary>
    private static string QpdfSays(byte[] file, string password)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-owner-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, file);
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("qpdf") { RedirectStandardOutput = true, UseShellExecute = false };
            foreach (var argument in new[] { "--show-encryption", "--check", "--password=" + password, path })
                start.ArgumentList.Add(argument);
            System.Diagnostics.Process? process = null;
            try
            {
                process = System.Diagnostics.Process.Start(start);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                OracleTools.Require(false, "qpdf not on PATH");
            }
            using (process)
            {
                var said = process!.StandardOutput.ReadToEnd();
                process.WaitForExit();
                process.ExitCode.Should().BeOneOf([0, 3], said);
                return said;
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256, "user")]
    [InlineData(PdfEncryptionAlgorithm.Aes128, "user")]
    [InlineData(PdfEncryptionAlgorithm.Aes256, "")]
    [InlineData(PdfEncryptionAlgorithm.Aes128, "")]
    [InlineData(PdfEncryptionAlgorithm.Aes128, "a password longer than the 32 bytes in use")]
    public void OwnerPassword_LiftsRestrictionsAndSurvivesASave(PdfEncryptionAlgorithm algorithm, string userPassword)
    {
        var file = Encrypted(algorithm, userPassword, "owner");

        using var asUser = Open(file, userPassword);
        asUser.EffectivePermissions.RawValue.Should().Be(Restricted);

        using var asOwner = Open(file, "owner");
        asOwner.OpenedWithOwnerPassword.Should().BeTrue();
        asOwner.Permissions.RawValue.Should().Be(Restricted, "the file still says so");
        asOwner.EffectivePermissions.Should().Be(PdfPermissions.AllAllowed);

        var saved = asOwner.SaveToBytes(asOwner.GetReEncryptionOptions("owner"));
        BothPasswordsOpen(saved, userPassword, "owner");
        using var savedAsUser = Open(saved, userPassword);
        savedAsUser.EffectivePermissions.RawValue.Should().Be(Restricted, "a save lifts nothing for others");
    }

    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256)]
    [InlineData(PdfEncryptionAlgorithm.Aes128)]
    public void APasswordThatIsBoth_CountsAsTheUsers(PdfEncryptionAlgorithm algorithm)
    {
        using var document = Open(Encrypted(algorithm, "same", "same"), "same");

        document.OpenedWithOwnerPassword.Should().BeFalse();
        document.EffectivePermissions.RawValue.Should().Be(Restricted);
    }

    private static void BothPasswordsOpen(byte[] file, string userPassword, string ownerPassword)
    {
        using var asUser = Open(file, userPassword);
        asUser.Title.Should().Be("secret");
        asUser.OpenedWithOwnerPassword.Should().BeFalse();
        using var asOwner = Open(file, ownerPassword);
        asOwner.Title.Should().Be("secret");
        asOwner.OpenedWithOwnerPassword.Should().BeTrue();
    }

    private static PdfDocument Open(byte[] file, string? password) =>
        PdfDocument.Open(file, new PdfOpenOptions { UserPassword = password });

    private static byte[] Encrypted(PdfEncryptionAlgorithm algorithm, string userPassword, string ownerPassword)
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();
        document.SetTitle("secret");
        return document.SaveToBytes(new PdfEncryptionOptions
        {
            Algorithm = algorithm,
            UserPassword = userPassword,
            OwnerPassword = ownerPassword,
            Permissions = Restricted,
        });
    }

    /// <summary>RC4 with 40 bits, opens without a password, printing and comments denied.</summary>
    private const string QpdfR2Restricted =
        "JVBERi0xLjQKJb/3ov4KMSAwIG9iago8PCAvUGFnZXMgMyAwIFIgL1R5cGUgL0NhdGFsb2cgPj4KZW5kb2JqCjIgMCBvYmoKPDwgL1RpdGxlIDxiMzYxYzk4" +
        "YzEwZmU+ID4+CmVuZG9iagozIDAgb2JqCjw8IC9Db3VudCAxIC9LaWRzIFsgNCAwIFIgXSAvVHlwZSAvUGFnZXMgPj4KZW5kb2JqCjQgMCBvYmoKPDwgL0Nv" +
        "bnRlbnRzIDUgMCBSIC9NZWRpYUJveCBbIDAgMCA2MTIgNzkyIF0gL1BhcmVudCAzIDAgUiAvUmVzb3VyY2VzIDw8ID4+IC9UeXBlIC9QYWdlID4+CmVuZG9i" +
        "ago1IDAgb2JqCjw8IC9MZW5ndGggMCAvRmlsdGVyIC9GbGF0ZURlY29kZSA+PgpzdHJlYW0KZW5kc3RyZWFtCmVuZG9iago2IDAgb2JqCjw8IC9GaWx0ZXIg" +
        "L1N0YW5kYXJkIC9MZW5ndGggNDAgL08gPGVkMjJmYTgwMTRmZDI4NTk1ZGQ1MTk2YzlhOTUwZDA0ZGQ2N2Y2ODNhMTA3NTk3MzgyMTUyNzU1OTdmMzFkOTc+" +
        "IC9QIC00MCAvUiAyIC9VIDxmMTc3Zjk5ZjgwNmZhYzMzMGZhNjY3MjIxMDMwOWUwNDEyMTZjN2E2YjhlMjI2ZDQ4YmM4NTM5MThmOGZjMDMyPiAvViAxID4+" +
        "CmVuZG9iagp4cmVmCjAgNwowMDAwMDAwMDAwIDY1NTM1IGYgCjAwMDAwMDAwMTUgMDAwMDAgbiAKMDAwMDAwMDA2NCAwMDAwMCBuIAowMDAwMDAwMTA3IDAw" +
        "MDAwIG4gCjAwMDAwMDAxNjYgMDAwMDAgbiAKMDAwMDAwMDI3MiAwMDAwMCBuIAowMDAwMDAwMzQxIDAwMDAwIG4gCnRyYWlsZXIgPDwgL0luZm8gMiAwIFIg" +
        "L1Jvb3QgMSAwIFIgL1NpemUgNyAvSUQgWzwzMTQxNTkyNjUzNTg5NzkzMjM4NDYyNjQzMzgzMjc5NT48MzE0MTU5MjY1MzU4OTc5MzIzODQ2MjY0MzM4MzI3" +
        "OTU+XSAvRW5jcnlwdCA2IDAgUiA+PgpzdGFydHhyZWYKNTQ4CiUlRU9GCg==";

    private const string QpdfR2 =
        "JVBERi0xLjMKJb/3ov4KMSAwIG9iago8PCAvUGFnZXMgMyAwIFIgL1R5cGUgL0NhdGFsb2cgPj4KZW5kb2JqCjIgMCBvYmoKPDwgL1RpdGxlICjaY1woODcm" +
        "KSA+PgplbmRvYmoKMyAwIG9iago8PCAvQ291bnQgMSAvS2lkcyBbIDQgMCBSIF0gL1R5cGUgL1BhZ2VzID4+CmVuZG9iago0IDAgb2JqCjw8IC9Db250ZW50" +
        "cyA1IDAgUiAvTWVkaWFCb3ggWyAwIDAgNjEyIDc5MiBdIC9QYXJlbnQgMyAwIFIgL1Jlc291cmNlcyA8PCA+PiAvVHlwZSAvUGFnZSA+PgplbmRvYmoKNSAw" +
        "IG9iago8PCAvTGVuZ3RoIDAgL0ZpbHRlciAvRmxhdGVEZWNvZGUgPj4Kc3RyZWFtCgplbmRzdHJlYW0KZW5kb2JqCjYgMCBvYmoKPDwgL0ZpbHRlciAvU3Rh" +
        "bmRhcmQgL0xlbmd0aCA0MCAvTyA8YjBlZWQxYWM3N2JhOGFhNzc3OGIxOTRmZWYyZTY4MGNiZDFmMDljZjcwNjc0OWRkYWRhZjVlYzNjZDIwNWJlMT4gL1Ag" +
        "LTEyIC9SIDIgL1UgPGMyMWE4YTAzY2FiNmM4ZTJkNmNkMTg0N2NjZTJlYmRmZTQ1NWJkYjlmZmM1YjA1NGNiYmQ5MWZmODdjZjUyMmM+IC9WIDEgPj4KZW5k" +
        "b2JqCnhyZWYKMCA3CjAwMDAwMDAwMDAgNjU1MzUgZiAKMDAwMDAwMDAxNSAwMDAwMCBuIAowMDAwMDAwMDY0IDAwMDAwIG4gCjAwMDAwMDAxMDIgMDAwMDAg" +
        "biAKMDAwMDAwMDE2MSAwMDAwMCBuIAowMDAwMDAwMjY3IDAwMDAwIG4gCjAwMDAwMDAzMzcgMDAwMDAgbiAKdHJhaWxlciA8PCAvSW5mbyAyIDAgUiAvUm9v" +
        "dCAxIDAgUiAvU2l6ZSA3IC9JRCBbPDMxNDE1OTI2NTM1ODk3OTMyMzg0NjI2NDMzODMyNzk1PjwzMTQxNTkyNjUzNTg5NzkzMjM4NDYyNjQzMzgzMjc5NT5d" +
        "IC9FbmNyeXB0IDYgMCBSID4+CnN0YXJ0eHJlZgo1NDQKJSVFT0YK";

    private const string QpdfR3 =
        "JVBERi0xLjQKJb/3ov4KMSAwIG9iago8PCAvUGFnZXMgMyAwIFIgL1R5cGUgL0NhdGFsb2cgPj4KZW5kb2JqCjIgMCBvYmoKPDwgL1RpdGxlIDxkZTI3ODE0" +
        "MmFlNTg+ID4+CmVuZG9iagozIDAgb2JqCjw8IC9Db3VudCAxIC9LaWRzIFsgNCAwIFIgXSAvVHlwZSAvUGFnZXMgPj4KZW5kb2JqCjQgMCBvYmoKPDwgL0Nv" +
        "bnRlbnRzIDUgMCBSIC9NZWRpYUJveCBbIDAgMCA2MTIgNzkyIF0gL1BhcmVudCAzIDAgUiAvUmVzb3VyY2VzIDw8ID4+IC9UeXBlIC9QYWdlID4+CmVuZG9i" +
        "ago1IDAgb2JqCjw8IC9MZW5ndGggMCAvRmlsdGVyIC9GbGF0ZURlY29kZSA+PgpzdHJlYW0KCmVuZHN0cmVhbQplbmRvYmoKNiAwIG9iago8PCAvRmlsdGVy" +
        "IC9TdGFuZGFyZCAvTGVuZ3RoIDEyOCAvTyA8MGRlMjg4MmQwYWJlZDk0ZDdiNjA2MmI1ZGU2MDVjZjNkNTYwODg1MmJlMjg2NjE4ZDEwODJmZjA2MTUzYjQx" +
        "ZD4gL1AgLTEwMjggL1IgMyAvVSA8NGE2NzMwNThmM2M5YTEyYjA4NjE0ZDRmMjVkYmY0ZTYwMDIxNDQ2OTkwYjllNDExNDA3MWE0ZDkxMDQ5ODRjMT4gL1Yg" +
        "MiA+PgplbmRvYmoKeHJlZgowIDcKMDAwMDAwMDAwMCA2NTUzNSBmIAowMDAwMDAwMDE1IDAwMDAwIG4gCjAwMDAwMDAwNjQgMDAwMDAgbiAKMDAwMDAwMDEw" +
        "NyAwMDAwMCBuIAowMDAwMDAwMTY2IDAwMDAwIG4gCjAwMDAwMDAyNzIgMDAwMDAgbiAKMDAwMDAwMDM0MiAwMDAwMCBuIAp0cmFpbGVyIDw8IC9JbmZvIDIg" +
        "MCBSIC9Sb290IDEgMCBSIC9TaXplIDcgL0lEIFs8MzE0MTU5MjY1MzU4OTc5MzIzODQ2MjY0MzM4MzI3OTU+PDMxNDE1OTI2NTM1ODk3OTMyMzg0NjI2NDMz" +
        "ODMyNzk1Pl0gL0VuY3J5cHQgNiAwIFIgPj4Kc3RhcnR4cmVmCjU1MgolJUVPRgo=";

    private const string QpdfR5 =
        "JVBERi0xLjcKJb/3ov4KMSAwIG9iago8PCAvRXh0ZW5zaW9ucyA8PCAvQURCRSA8PCAvQmFzZVZlcnNpb24gLzEuNyAvRXh0ZW5zaW9uTGV2ZWwgMyA+PiA+" +
        "PiAvUGFnZXMgMyAwIFIgL1R5cGUgL0NhdGFsb2cgPj4KZW5kb2JqCjIgMCBvYmoKPDwgL1RpdGxlIDwwOWJmOGFmZDJlMDBiNTZjYjg3NTgwZGRjMThmMzU0" +
        "NmExN2VlODc0NjNiOTgwMDkxMzBhYmVlYTVlMDZmZjQ3PiA+PgplbmRvYmoKMyAwIG9iago8PCAvQ291bnQgMSAvS2lkcyBbIDQgMCBSIF0gL1R5cGUgL1Bh" +
        "Z2VzID4+CmVuZG9iago0IDAgb2JqCjw8IC9Db250ZW50cyA1IDAgUiAvTWVkaWFCb3ggWyAwIDAgNjEyIDc5MiBdIC9QYXJlbnQgMyAwIFIgL1Jlc291cmNl" +
        "cyA8PCA+PiAvVHlwZSAvUGFnZSA+PgplbmRvYmoKNSAwIG9iago8PCAvTGVuZ3RoIDMyIC9GaWx0ZXIgL0ZsYXRlRGVjb2RlID4+CnN0cmVhbQob9HFF9MEw" +
        "aaeCq7IDIYtnkRc8bnOg6Z5MwHzt9VbIjQplbmRzdHJlYW0KZW5kb2JqCjYgMCBvYmoKPDwgL0NGIDw8IC9TdGRDRiA8PCAvQXV0aEV2ZW50IC9Eb2NPcGVu" +
        "IC9DRk0gL0FFU1YzIC9MZW5ndGggMzIgPj4gPj4gL0ZpbHRlciAvU3RhbmRhcmQgL0xlbmd0aCAyNTYgL08gPGE4MmFiZWQxYjJmN2VmOTBkYTk1NjRjZGU1" +
        "NWRkYzk4ODdjZThjNGMyODAxOWM2OTVjNWQ2MmI5ZGVhZWRlNGY4YThmZGM5YTRkZTVhMTc2OWU3ODA2Yjc5ZWNmZmU3Mz4gL09FIDw4Y2EwNDM2ZDJmNmEy" +
        "YTVlNjU4OWIyN2FkNTI4MDM5MzA5MTcxNzZkZTdkNTRkODhiNWNiZmQ2YzViMGZhYzk0PiAvUCAtMTAyOCAvUGVybXMgPGFhNTI0NWFjOWNkZGJhMDIwZTI0" +
        "NDczY2FjM2NjYzU0PiAvUiA1IC9TdG1GIC9TdGRDRiAvU3RyRiAvU3RkQ0YgL1UgPDExNTc1N2YyZjQ3NWUyZmI5MmE0NjM1ODA4YzJhMDQ5MmE3MDJkZGU5" +
        "M2I2YmE3ZWFlYTdkOWRjNDU4YzU2Nzg1OGRhYTM4N2MyMGFiMzE1ZGI3MGEyNjdkOTRjYjMzND4gL1VFIDxhOWZiY2M0ZTE4YjM0ODNiZjc2NDViNzg5OWJk" +
        "N2UyMTc5YTA1MzBlOWNkNmE3Nzg3MjljYWU0MjU1YzkxMzY0PiAvViA1ID4+CmVuZG9iagp4cmVmCjAgNwowMDAwMDAwMDAwIDY1NTM1IGYgCjAwMDAwMDAw" +
        "MTUgMDAwMDAgbiAKMDAwMDAwMDEzMCAwMDAwMCBuIAowMDAwMDAwMjI1IDAwMDAwIG4gCjAwMDAwMDAyODQgMDAwMDAgbiAKMDAwMDAwMDM5MCAwMDAwMCBu" +
        "IAowMDAwMDAwNDkzIDAwMDAwIG4gCnRyYWlsZXIgPDwgL0luZm8gMiAwIFIgL1Jvb3QgMSAwIFIgL1NpemUgNyAvSUQgWzwzMTQxNTkyNjUzNTg5NzkzMjM4" +
        "NDYyNjQzMzgzMjc5NT48MzE0MTU5MjY1MzU4OTc5MzIzODQ2MjY0MzM4MzI3OTU+XSAvRW5jcnlwdCA2IDAgUiA+PgpzdGFydHhyZWYKMTA0MwolJUVPRgo=";

    private const string QpdfR6 =
        "JVBERi0xLjcKJb/3ov4KMSAwIG9iago8PCAvRXh0ZW5zaW9ucyA8PCAvQURCRSA8PCAvQmFzZVZlcnNpb24gLzEuNyAvRXh0ZW5zaW9uTGV2ZWwgOCA+PiA+" +
        "PiAvUGFnZXMgMyAwIFIgL1R5cGUgL0NhdGFsb2cgPj4KZW5kb2JqCjIgMCBvYmoKPDwgL1RpdGxlIDw5NjE0M2U3OWI2OGJhYjNlNWIzZTExMDI0NDU1OGU3" +
        "OWM4MmYzNWM1ZjE0ZTNhYTRiZDQyMjU0NzcyOTlkODE3PiA+PgplbmRvYmoKMyAwIG9iago8PCAvQ291bnQgMSAvS2lkcyBbIDQgMCBSIF0gL1R5cGUgL1Bh" +
        "Z2VzID4+CmVuZG9iago0IDAgb2JqCjw8IC9Db250ZW50cyA1IDAgUiAvTWVkaWFCb3ggWyAwIDAgNjEyIDc5MiBdIC9QYXJlbnQgMyAwIFIgL1Jlc291cmNl" +
        "cyA8PCA+PiAvVHlwZSAvUGFnZSA+PgplbmRvYmoKNSAwIG9iago8PCAvTGVuZ3RoIDMyIC9GaWx0ZXIgL0ZsYXRlRGVjb2RlID4+CnN0cmVhbQqqQ5IiOv6v" +
        "oVRkpikaI+CYNjwMJCmd6mOa+aXi+ypgAwplbmRzdHJlYW0KZW5kb2JqCjYgMCBvYmoKPDwgL0NGIDw8IC9TdGRDRiA8PCAvQXV0aEV2ZW50IC9Eb2NPcGVu" +
        "IC9DRk0gL0FFU1YzIC9MZW5ndGggMzIgPj4gPj4gL0ZpbHRlciAvU3RhbmRhcmQgL0xlbmd0aCAyNTYgL08gPGRhMjFlMzNlMTY3NGE1Nzc5MjNkYjkxZTY4" +
        "MTBjYzQ2ZDFhZjg1YmEwODMzZWVkMmZmY2U5ZjY2N2IzMzRhZThmYmQ5ZTUzMTA3Yzk5ZmNjNTc0MmI5ZjE1NTg2NjZiYj4gL09FIDwyM2EwN2NhNjA3ZTdm" +
        "Y2ZjYWI4N2VlZWZkNmNlMTExOTQ0YTdhNmRkNTAyYWM2MTdhMmMxMTIwMmFiMzYyZjllPiAvUCAtMTAyOCAvUGVybXMgPDNjMzc5Njc0ZTczZmNlNWNhODc3" +
        "MmUxNmYxMDc4Y2IxPiAvUiA2IC9TdG1GIC9TdGRDRiAvU3RyRiAvU3RkQ0YgL1UgPGE0M2Y4NTBlMDZjNDk4NDZhMjI2MWJkMTliZmRiYjIyNTZiYmIzY2Ix" +
        "N2NjMzQ5ZjY4YjcxMzM4Y2IxYzU0M2FmN2FkZjBmODZkMDk1NDMyZjQxY2Y5NjU5ZjUyNWJjZj4gL1VFIDwxMTU3N2JhMDRhYjI5MjU5MDQ4NWZlZmU3Mjc5" +
        "ZGNmMTFkYjZlZTNlZmU2N2JmMjAxNTM4Yjc4NmRiYWMzYjUwPiAvViA1ID4+CmVuZG9iagp4cmVmCjAgNwowMDAwMDAwMDAwIDY1NTM1IGYgCjAwMDAwMDAw" +
        "MTUgMDAwMDAgbiAKMDAwMDAwMDEzMCAwMDAwMCBuIAowMDAwMDAwMjI1IDAwMDAwIG4gCjAwMDAwMDAyODQgMDAwMDAgbiAKMDAwMDAwMDM5MCAwMDAwMCBu" +
        "IAowMDAwMDAwNDkzIDAwMDAwIG4gCnRyYWlsZXIgPDwgL0luZm8gMiAwIFIgL1Jvb3QgMSAwIFIgL1NpemUgNyAvSUQgWzwzMTQxNTkyNjUzNTg5NzkzMjM4" +
        "NDYyNjQzMzgzMjc5NT48MzE0MTU5MjY1MzU4OTc5MzIzODQ2MjY0MzM4MzI3OTU+XSAvRW5jcnlwdCA2IDAgUiA+PgpzdGFydHhyZWYKMTA0MwolJUVPRgo=";
}
