using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport.Content;
using Xunit;

namespace Excise.Content.Tests;

/// <summary>
/// #2386 step 6c: the walker is the one interpreter of the §8.4.3 line style the renderer
/// strokes with: w, J, j, M and d, the ExtGState /LW /LC /LJ /ML /D entries, and q/Q.
/// </summary>
public class WalkerLineStyleTests
{
    private readonly record struct Stroke(double Width, int Cap, int Join, double Miter, double[]? Dash, double Phase);

    private struct StrokeSink : IContentStreamSink
    {
        public ContentStreamWalker Walker;
        public List<Stroke> Strokes;

        public void OnOperator(string name, List<PdfObject> operands)
        {
            if (name == "S")
                Strokes.Add(new Stroke(Walker.LineWidth, Walker.LineCap, Walker.LineJoin, Walker.MiterLimit, Walker.Dash.Array, Walker.Dash.Phase));
        }

        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnTextShowBegin() { }
        public void OnStringBegin() { }
        public void OnGlyph(in WalkedGlyph glyph) { }
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(System.ReadOnlySpan<byte> skipped) { }
    }

    private static List<Stroke> Walk(string content, string extGStates = "")
    {
        using var document = PdfDocument.Open(ContentStreamFixture.Build(content,
            extraResources: extGStates.Length == 0 ? "" : $"/ExtGState << {extGStates} >>"));
        var page = document.GetPage(1);
        var walker = new ContentStreamWalker(page.GetContentStreamBytes(), page);
        var sink = new StrokeSink { Walker = walker, Strokes = [] };
        walker.Walk(ref sink);
        return sink.Strokes;
    }

    [Fact]
    public void Operators_SetEachParameter_AndQRestoresThem()
    {
        var strokes = Walk("S q 3 w 1 J 2 j 4 M [6 2] 1 d S Q S");

        strokes.Should().HaveCount(3);
        strokes[0].Should().Be(new Stroke(1, 0, 0, 10, null, 0), "§8.4.1 initial values: a solid line");
        strokes[1].Width.Should().Be(3);
        strokes[1].Cap.Should().Be(1);
        strokes[1].Join.Should().Be(2);
        strokes[1].Miter.Should().Be(4);
        strokes[1].Dash.Should().Equal(6, 2);
        strokes[1].Phase.Should().Be(1);
        strokes[2].Should().Be(strokes[0], "Q restores the line style q saved");
    }

    [Theory]
    [InlineData("[] 0 d", "an empty array")]
    [InlineData("[0 0] 3 d", "all-zero lengths")]
    [InlineData("[-2 /x] 1 d", "no usable length")]
    public void ADashWithNoLength_IsASolidLine(string dash, string what)
    {
        var strokes = Walk($"[4] 0 d {dash} S");
        strokes.Single().Dash.Should().BeNull(what);
        strokes.Single().Phase.Should().Be(0, what);
    }

    [Fact]
    public void NegativeAndNonNumericLengths_AreDropped()
    {
        Walk("[3 -1 /x 2] 0 d S").Single().Dash.Should().Equal(3, 2);
    }

    [Fact]
    public void ExtGState_SetsTheLineStyle_IncludingTheDash()
    {
        var strokes = Walk("/G1 gs S /G2 gs S",
            "/G1 << /LW 2.5 /LC 2 /LJ 1 /ML 3 /D [[5 1] 2] >> /G2 << /D [[]] >>");

        strokes[0].Should().BeEquivalentTo(new Stroke(2.5, 2, 1, 3, [5, 1], 2));
        strokes[1].Dash.Should().BeNull("an ExtGState /D with an empty array is a solid line");
        strokes[1].Width.Should().Be(2.5, "entries the second ExtGState omits keep their values");
    }
}
