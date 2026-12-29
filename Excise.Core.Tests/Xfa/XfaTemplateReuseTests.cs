using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Xfa;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Xfa;

/// <summary>
/// #2629: every entry read the form's whole template three times and froze the window. A fill changes only
/// the datasets, so the template, its resolved tree and its pictures are kept, and read again whenever
/// their text or its surroundings changed.
/// </summary>
public class XfaTemplateReuseTests
{
    private const string Name = "form1[0].S[0].Name[0]";

    private static PdfDocument LaidOut(string template, bool singleStream = false, IXfaImageDecoder? decoder = null)
        => LaidOut(XfaTestForms.BuildPdf(template, XfaTestForms.Data(XfaDynamicFillTests.FillData), singleStream: singleStream), decoder);

    private static PdfDocument LaidOut(byte[] pdf, IXfaImageDecoder? decoder = null)
    {
        var document = PdfDocument.Open(pdf);
        var result = document.ApplyXfaLayout(new XfaLayoutOptions { ImageDecoder = decoder }, TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        return document;
    }

    private static void Set(PdfDocument document, string value) => document.GetAcroForm()!.FindField(Name)!.SetValue(value);

    private static XfaPackets Read(PdfDocument document)
    {
        XfaPackets.TryRead(document, out var packets, out var reason).Should().BeTrue(reason);
        return packets!;
    }

    private static PdfStream Packet(PdfDocument document, int index) => XfaPackets.ReadPacketStreams(document)![index];

    private static void Rewrite(PdfStream packet, Func<string, string> edit)
    {
        var before = Encoding.UTF8.GetString(packet.DecodedData);
        var after = edit(before);
        after.Should().NotBe(before);
        packet.DecodedData = Encoding.UTF8.GetBytes(after);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFill_KeepsTheTemplateAndReadsTheNewData(bool singleStream)
    {
        using var document = LaidOut(XfaDynamicFillTests.FillTemplate, singleStream);
        // Writing a single stream back may spell its tags differently, once.
        Set(document, "First");
        var before = Read(document);
        var resolved = document.XfaFillSession!.Form.Element;

        Set(document, "Second");

        var after = Read(document);
        after.Template.Should().BeSameAs(before.Template);
        document.XfaFillSession!.Form.Element.Should().BeSameAs(resolved);
        after.DataRoot!.Descendants("Name").Single().Value.Should().Be("Second");
        after.Datasets!.Parent!.Elements().Should().ContainSingle("nothing stands in for the template in what is read");
    }

    [Fact]
    public void AFill_WritesTheSamePagesAsOneThatReadsEverythingAgain()
    {
        using var kept = LaidOut(XfaDynamicFillTests.FillTemplate);
        using var reread = LaidOut(XfaDynamicFillTests.FillTemplate);
        foreach (var value in new[] { "Grace", "Katherine Johnson", "" })
        {
            Set(kept, value);
            reread.XfaPacketsMemo = null;
            Set(reread, value);
            reread.Pages[0].GetContentStreamBytes().Should().Equal(kept.Pages[0].GetContentStreamBytes());
            Read(reread).Datasets!.ToString().Should().Be(Read(kept).Datasets!.ToString());
        }
    }

    [Fact]
    public void AChangedTemplate_IsReadAgain()
    {
        using var document = LaidOut(XfaDynamicFillTests.FillTemplate);
        var before = Read(document).Template;

        Rewrite(Packet(document, 1), xml => xml.Replace("name=\"City\"", "name=\"Town\"", StringComparison.Ordinal));

        var after = Read(document).Template;
        after.Should().NotBeSameAs(before);
        after.ToString().Should().Contain("Town").And.NotContain("City");
    }

    [Fact]
    public void ATemplateMovedIntoAComment_IsNoTemplate()
    {
        using var document = LaidOut(XfaDynamicFillTests.FillTemplate);
        Rewrite(Packet(document, 0), xml => xml + "<!--");
        Rewrite(Packet(document, 2), xml => "-->" + xml);

        XfaPackets.TryRead(document, out _, out var reason).Should().BeFalse();
        reason.Should().Contain("no readable template");
    }

    [Fact]
    public void AnotherRoot_ReadsTheTemplateAgain()
    {
        using var document = LaidOut(XfaDynamicFillTests.FillTemplate);
        var before = Read(document).Template;

        Rewrite(Packet(document, 0), xml => xml.Replace(">", " xml:space=\"preserve\">", StringComparison.Ordinal));

        Read(document).Template.Should().NotBeSameAs(before);
    }

    /// <summary>
    /// Templates whose text cannot be told apart by its tags are read each time. In the first, the end of the
    /// inner element is not the end of the template.
    /// </summary>
    [Theory]
    [InlineData("<extras><template/></extras>")]
    [InlineData("<desc><text name=\"a>b\">]]&gt;</text></desc>")]
    [InlineData("<!-- </template> -->")]
    [InlineData("<desc><text><![CDATA[</template>]]></text></desc>")]
    public void OddTemplates_AreReadWhole(string extra)
    {
        var template = XfaDynamicFillTests.FillTemplate.Replace("</template>", extra + "</template>", StringComparison.Ordinal);
        using var document = LaidOut(template);
        var before = Read(document).Template.ToString();

        Set(document, "Grace");

        Read(document).Template.ToString().Should().Be(before);
        document.GetAcroForm()!.FindField(Name)!.Value.Should().Be("Grace");
    }

    [Fact]
    public void ATemplateElementOfAnotherPacket_IsNotTaken()
    {
        const string config = "<config xmlns=\"http://www.xfa.org/schema/xci/3.0/\"><present><template><base/></template></present></config>";
        using var document = LaidOut(XfaTestForms.BuildPdfFromXdp(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?><xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">" + config + XfaDynamicFillTests.FillTemplate
            + "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data/></xfa:datasets></xdp:xdp>"));
        Set(document, "First");
        var before = Read(document);

        Set(document, "Second");

        var after = Read(document);
        after.Template.Should().BeSameAs(before.Template);
        after.Template.Name.NamespaceName.Should().Be(XfaTestForms.TemplateNamespace);
    }

    [Fact]
    public void ChangedLocales_ResolveTheTemplateAgain()
    {
        static string Locales(string name) => $"<localeSet xmlns=\"http://www.xfa.org/schema/xfa-locale-set/2.7/\"><locale name=\"{name}\"/></localeSet>";
        using var document = LaidOut(XfaTestForms.BuildPdfFromXdp(
            "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">" + XfaDynamicFillTests.FillTemplate + Locales("fr") + "</xdp:xdp>"));
        var budget = new XfaBudget(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var packets = Read(document);
        var root = packets.ResolveTemplate(budget, new XfaReport()).Root;
        packets.ResolveTemplate(budget, new XfaReport()).Root.Should().BeSameAs(root);

        Rewrite(Packet(document, 0), xml => xml.Replace("\"fr\"", "\"de\"", StringComparison.Ordinal));

        var changed = Read(document);
        changed.Template.Should().BeSameAs(packets.Template);
        var again = changed.ResolveTemplate(budget, new XfaReport()).Root;
        XfaLocaleSet.Of(again).Resolve("de").Should().NotBeNull();
        XfaLocaleSet.Of(root).Resolve("de").Should().BeNull();
    }

    [Fact]
    public void NotesAboutTheTemplate_AreMadeOnEveryReading()
    {
        var template = XfaDynamicFillTests.FillTemplate.Replace("<field name=\"City\"", "<field use=\"#gone\" name=\"City\"", StringComparison.Ordinal);
        using var document = LaidOut(template);
        var budget = new XfaBudget(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        for (int i = 0; i < 2; i++)
        {
            var report = new XfaReport();
            Read(document).ResolveTemplate(budget, report);
            report.Notes.Should().Equal("prototype reference to a missing id ignored");
        }
    }

    // ------------------------------------------------------------ pictures

    private sealed class CountingDecoder(bool readable) : IXfaImageDecoder
    {
        public int Reads { get; private set; }

        public (int Width, int Height)? ReadSize(byte[] bytes)
        {
            Reads++;
            return readable ? (2, 1) : null;
        }

        public XfaDecodedImage? Decode(byte[] bytes) => new(2, 1, [255, 0, 0, 0, 255, 0], null);
    }

    private static readonly string WithLogo = XfaDynamicFillTests.FillTemplate.Replace("<subform name=\"S\"",
        "<draw name=\"Logo\" x=\"5in\" y=\"0in\" w=\"1in\" h=\"1in\"><value><image contentType=\"image/png\">"
        + Convert.ToBase64String([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0]) + "</image></value></draw><subform name=\"S\"",
        StringComparison.Ordinal);

    [Fact]
    public void ATemplatePicture_IsDecodedOnce_AndDrawnAfterEveryFill()
    {
        var decoder = new CountingDecoder(readable: true);
        using var document = LaidOut(WithLogo, decoder: decoder);
        var drawn = Logo(document);

        Set(document, "First");
        Set(document, "Second");

        decoder.Reads.Should().Be(1);
        Logo(document).Should().BeSameAs(drawn);
    }

    [Fact]
    public void APictureEditedOnThePage_IsDrawnFromTheTemplateAgain()
    {
        var decoder = new CountingDecoder(readable: true);
        using var document = LaidOut(WithLogo, decoder: decoder);
        var edited = Logo(document);
        edited["Width"] = new PdfInteger(1);

        Set(document, "First");

        Logo(document).Should().NotBeSameAs(edited);
        Logo(document).GetDirectInt("Width", 0).Should().Be(2);
    }

    [Fact]
    public void APictureThatCannotBeDrawn_IsReportedOnEveryLayout()
    {
        var decoder = new CountingDecoder(readable: false);
        using var document = LaidOut(WithLogo, decoder: decoder);
        for (int i = 0; i < 2; i++)
        {
            PdfXfaLayout.Relayout(document, document.XfaFillSession!, TestContext.Current.CancellationToken)
                .Should().Contain("PNG images that could not be decoded not drawn");
        }
        decoder.Reads.Should().Be(1);
    }

    private static PdfStream Logo(PdfDocument document)
    {
        var resources = (PdfDictionary)document.Resolve(document.Pages[0].Dictionary.GetOptional("Resources")!);
        var images = (PdfDictionary)document.Resolve(resources.GetOptional("XObject")!);
        return (PdfStream)document.Resolve(images.Values.Single());
    }

    // ------------------------------------------------------------ the fallback font

    private static readonly string WithGreek = XfaDynamicFillTests.FillTemplate.Replace("<subform name=\"S\"",
        "<draw name=\"Label\" x=\"5in\" y=\"0in\" w=\"2in\" h=\"0.3in\"><value><text>\u03a9</text></value></draw><subform name=\"S\"",
        StringComparison.Ordinal);

    private static void NeedFallbackFont()
        => Assert.SkipUnless(XfaFallbackFont.ForDocument(1, out _) != null, "no wide-coverage Unicode font from XfaFallbackFont's list is installed");

    private static int EmbeddedPrograms(PdfDocument document)
        => document.GetAllObjects().Count(o => o.Object is PdfDictionary d && (d.ContainsKey("FontFile2") || d.ContainsKey("FontFile3")));

    [Fact]
    public void Fills_KeepTheFontFileLoaded_AndDoNotPileUpFonts()
    {
        NeedFallbackFont();
        using var document = LaidOut(WithGreek);
        var loaded = document.XfaFallbackEmbedding!.Loaded;
        loaded.Should().NotBeNull();

        for (int i = 0; i < 4; i++)
        {
            GC.Collect();
            Set(document, "\u041f" + i);
            document.XfaFallbackEmbedding!.Loaded.Should().BeSameAs(loaded);
        }

        EmbeddedPrograms(document).Should().Be(2, "this layout's and the one before, which may still be drawn");
        document.Pages[0].Text.Should().Contain("\u03a9");
        using var saved = PdfDocument.Open(document.SaveToBytes());
        EmbeddedPrograms(saved).Should().Be(1);
        saved.Pages[0].Text.Should().Contain("\u03a9");
    }

    [Fact]
    public void AFillAfterASave_HasItsOwnCharacters_AndNoneOfTheOldValue()
    {
        NeedFallbackFont();
        using var document = LaidOut(WithGreek);
        Set(document, "\u041f");
        document.SaveToBytes();

        Set(document, "\u0416");

        using var saved = PdfDocument.Open(document.SaveToBytes());
        var maps = string.Concat(saved.GetAllObjects().Select(o => o.Object).OfType<PdfStream>()
            .Select(stream => Encoding.Latin1.GetString(stream.DecodedDataOrEmpty)).Where(text => text.Contains("beginbfchar", StringComparison.Ordinal)));
        maps.Should().Contain("<0416>").And.Contain("<03A9>").And.NotContain("<041F>");
    }

    [Fact]
    public void AnAbandonedLayout_LeavesTheFontOfThePages()
    {
        NeedFallbackFont();
        using var document = LaidOut(WithGreek);
        var fonts = document.XfaFallbackEmbedding!;

        fonts.Begin().Should().NotBeNull();
        fonts.Abandon();
        fonts.Begin().Should().NotBeNull();
        fonts.Complete();
        fonts.Abandon();

        EmbeddedPrograms(document).Should().Be(1);
        using var saved = PdfDocument.Open(document.SaveToBytes());
        saved.Pages[0].Text.Should().Contain("\u03a9");
    }

    // ------------------------------------------------------------ object numbers

    [Fact]
    public void NewObjects_AreNumberedAfterTheHighest()
    {
        using var document = PdfDocument.Open(XfaTestForms.BuildPdf(XfaDynamicFillTests.FillTemplate));
        int highest = document.GetAllObjects().Max(o => o.ObjectNumber);
        document.AddIndirectObject(new PdfDictionary()).ObjectNum.Should().Be(highest + 1);
        document.AddIndirectObject(new PdfDictionary()).ObjectNum.Should().Be(highest + 2);
        document.RemoveObject(highest + 1);
        document.NextFreeObjectNumber.Should().Be(highest + 3);
        document.RemoveObject(highest + 2);
        document.NextFreeObjectNumber.Should().Be(highest + 1);
    }
}
