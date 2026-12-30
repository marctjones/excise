using System.Buffers.Binary;
using AwesomeAssertions;
using CoreJ2K.Configuration;
using Excise.Objects.Filters.Jpx;
using Xunit;

namespace Excise.Objects.Tests.Filters.Jpx;

/// <summary>
/// A codestream cut down to its lower resolutions holds the very samples CoreJ2K gives when it is asked for
/// that resolution of the whole. The three are 45 x 31 RGB with four resolutions, written by OpenJPEG.
/// </summary>
public class ReducedCodestreamTests
{
    private const string Reversible =
        "/0//UQAvAAAAAAAtAAAAHwAAAAAAAAAAAAAALQAAAB8AAAAAAAAAAAADBwEBBwEBBwEB/1IADAAAAAEAAwQEAAH/XAANQEBISFBISFBISFD/ZA"
        + "AlAAFDcmVhdGVkIGJ5IE9wZW5KUEVHIHZlcnNpb24gMi41LjT/kAAKAAAAAAFMAAH/k8+MYBFPhrc9/ioAlBkMd99IoBKJ9q9cxP7dF2TfQTAQ"
        + "zO5NWNqEOaMt+cFkBza1h74swcGALFu6ocGAA4Jfx8Bc+QbPjHAY39XSbVig1yP2fSA5RNqguQlTaKJ8NIMfeBy9lzNlgtWuhO4CJ4CAz4UJ8L"
        + "keZFZqtTkQGKfzhoc5+StAoY4o+2uwwuNWcjqG03XOL/jNFrkX/wxkBKQA0Vf7Ygc7hbTDM9RRxgUIX3Uh64HE3B5Vgz/NhICAzr07Rx8F0J68"
        + "v3PLBgeU26hK6cD2xcWcR3FyovCfI/oyIMUl1mvSGFnHSYlrRmQmynYuejR7YI6wQSMC55cVdaZwiwAwR5Gdcb/0a6HMiShvmL9CsX3pCdk5A0"
        + "WHzh1d5ujPdvtvW6J9JGIuD0xI4nS1VQv1kBCjeiRW2jnD+ZJZn//Z";

    private const string IrreversibleWithPrecincts =
        "/0//UQAvAAAAAAAtAAAAHwAAAAAAAAAAAAAALQAAAB8AAAAAAAAAAAADBwEBBwEBBwEB/1IAEAECAAEAAwEBAAARIjNE/1wAF0JnOGdQZ1BnaF"
        + "AFUAVQR1fTV9NXYv9kACUAAUNyZWF0ZWQgYnkgT3BlbkpQRUcgdmVyc2lvbiAyLjUuNP+QAAoAAAAAAiQAAf+Tx8AgCH7jRMfGEAh9Va7PmCgH"
        + "gVILIsPiBglP78fGEAh9Va7HyhAGWfkOx8wQDNiZacfGEAh9Va7D4AwGYinHwCAIfuLtx8YMCz4Ax8YQCQn0j8PmCAlPpbzHxgwLPgDAwwvt48"
        + "fMEAzYmWnHxgwLPgCAgICQRBCGgICh8YOCIAsYhgsKwEQADPSAocHB4MADpI8QPqqAoEQLNsPjBwPBwfAGDK6DCwVCDWd8gKBECzbB8QODgo+Y"
        + "KAn43gXzDCYKsnrARAAM9KBECzaQ+AMO4ACAgJCIJLeAgKOEhigC6dBAA4uFrraAgKfGLhwoH2MBTOc97Fr4nbgaOTxqsYCAxwkIocKAHf9amR"
        + "/BHam+m2qAgMPDw4aPEhr5G+K5IUkYpvbBu1MAGWxDSSJ0UtmAgMOiT4hEfAOAAwP7lR0B+RZ3vngIGRjNykpxPYCAgICAw4ePEx4kR3vecde8"
        + "ez2ruLD7Ze3R6EJiD+bLmr4FyoCAwxo6XDhgLtFnWXeZGcIYWRfYLtfvNbkfruLKeIuAgMeKhw0fASAuRb1JwlBdvTXqMvy2vfrzMFJyqyeCCx"
        + "zqgIDHwGx8J0fAeD3eRjc/yOeEaOJInLIvqAkMjy6V1yClHH/YOSSYelRFH/BBNZbBYAbdYYCAw4yPhQj4DRp/zvryOKOG1GdNXAOny962G8MC"
        + "HtLMZYzL8ntVoj+MaW9YbgegFZUg/9k=";

    private const string ByPosition =
        "/0//UQAvAAAAAAAtAAAAHwAAAAAAAAAAAAAALQAAAB8AAAAAAAAAAAADBwEBBwEBBwEB/1IADAADAAEAAwQEAAH/XAANQEBISFBISFBISFD/ZA"
        + "AlAAFDcmVhdGVkIGJ5IE9wZW5KUEVHIHZlcnNpb24gMi41LjT/kAAKAAAAAADdAAH/k8+AkBFPhrc9/ioAlICAgN8YcBKJ9q9cxP6hwYADgl+A"
        + "gN8Y0BDM7k1Y2oQ5oy35wWTHRp8QyfAUGN/V0m1YIDlE2qC5CVNoonw0H3gcvZczZYLVrs8dPLR1IFZqtTkQGKfzhoc5+StAKPtrsMLjVnI6ht"
        + "N1zi/4zRa5F/8MZGIHO4W0wzPUUcYFCF91IeuBxMy5y1FqAJ68v3PLBgeU26hKa9IYWcdJiWtGZCbKdi56NHtgjrBBIwLnlxVxv/RrocyJKG+Y"
        + "v0KxfekJ2TkDRf/Z";

    [Theory]
    [InlineData(Reversible, 1)]
    [InlineData(Reversible, 2)]
    [InlineData(Reversible, 3)]
    [InlineData(IrreversibleWithPrecincts, 1)]
    [InlineData(IrreversibleWithPrecincts, 2)]
    [InlineData(IrreversibleWithPrecincts, 3)]
    public void TheLowerResolutions_AreAnImageOfTheirOwn(string codestream, int levels)
    {
        var whole = Convert.FromBase64String(codestream);

        var reduced = ReducedCodestream.TryCreate(whole, levels);

        reduced.Should().NotBeNull();
        BinaryPrimitives.ReadUInt32BigEndian(reduced.AsSpan(8)).Should().Be((uint)(45 + (1 << levels) - 1) >> levels);
        Samples(reduced!, null).Should().Equal(Samples(whole, 3 - levels));
    }

    [Fact]
    public void PacketsInAnotherOrder_AreLeftAlone()
    {
        ReducedCodestream.TryCreate(Convert.FromBase64String(ByPosition), 1).Should().BeNull();
    }

    [Fact]
    public void MoreLevelsThanThereAre_AreLeftAlone()
    {
        ReducedCodestream.TryCreate(Convert.FromBase64String(Reversible), 4).Should().BeNull();
    }

    [Fact]
    public void ACodestreamCutShortAnywhere_IsNoError()
    {
        var whole = Convert.FromBase64String(IrreversibleWithPrecincts);
        for (var length = 0; length < whole.Length; length++)
            ReducedCodestream.TryCreate(whole.AsSpan(0, length), 1);
    }

    private static int[] Samples(byte[] codestream, int? resolution)
    {
        var configuration = new J2KDecoderConfiguration().WithColorSpace(false).WithVerbose(false);
        if (resolution is { } level)
            configuration = configuration.WithResolutionLevel(level);
        using var image = configuration.Decode(codestream).Image;
        return [image.Width, image.Height, .. Enumerable.Range(0, 3).SelectMany(image.GetComponent)];
    }
}
