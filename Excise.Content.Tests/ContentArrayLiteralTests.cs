using System.Text;
using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Core.Tests.Content;

/// <summary>
/// #2199: <c>true</c>, <c>false</c> and <c>null</c> are array elements (§7.3.6).
/// The walker dropped them, which shifted an inline image's
/// <c>/DP [null &lt;&lt;…&gt;&gt;]</c> onto the wrong filter. The rendered and
/// mutool-checked consequence is pinned in Excise.Rendering.Tests
/// (InlineImageArrayLiteralTests).
/// </summary>
public class ContentArrayLiteralTests
{
    [Fact]
    public void Walker_KeepsNullTrueFalseAsArrayElements()
    {
        var ops = new ContentStreamParser(Encoding.ASCII.GetBytes(
            "BI /W 1 /H 1 /BPC 8 /CS /G /DP [null << /Predictor 15 >>] ID \x00 EI [true false null 1] 0 d")).Parse().Operators;

        var dp = ops.Single(op => op.Name == "BI").Operands[0].Should().BeOfType<PdfDictionary>().Subject["DP"]
            .Should().BeOfType<PdfArray>().Subject;
        dp.Should().HaveCount(2, "the null is the first filter's parameters");
        dp[0].Should().BeOfType<PdfNull>();
        dp[1].Should().BeOfType<PdfDictionary>();

        var dash = ops.Single(op => op.Name == "d").Operands[0].Should().BeOfType<PdfArray>().Subject;
        dash.Should().HaveCount(4);
        dash[0].Should().Be(PdfBoolean.True);
        dash[1].Should().Be(PdfBoolean.False);
        dash[2].Should().BeOfType<PdfNull>();
    }
}
