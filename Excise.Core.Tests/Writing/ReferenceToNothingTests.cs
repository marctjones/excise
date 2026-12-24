using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.IO;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Core.Tests.Writing;

/// <summary>
/// A reference to an object the file does not have means null (ISO 32000-2 §7.3.10). What a save adds for
/// itself (object streams, the cross-reference stream, the encryption dictionary) must not take that number.
/// </summary>
public class ReferenceToNothingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_LeavesItNamingNothing(bool encrypt)
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(100, 100);
        var next = document.NextFreeObjectNumber;
        var missing = Enumerable.Range(next, 4).Select(number => new PdfReference(number, 0)).ToList();
        document.Catalog["Missing"] = new PdfArray(missing);

        var saved = encrypt
            ? document.SaveToBytes(new PdfEncryptionOptions { UserPassword = "secret" })
            : document.SaveToBytes();

        using var opened = PdfDocument.Open(saved, new PdfOpenOptions { UserPassword = encrypt ? "secret" : null });
        opened.PageCount.Should().Be(1);
        foreach (var reference in missing)
            opened.Resolve(reference).Should().Be(PdfNull.Instance);
    }
}
