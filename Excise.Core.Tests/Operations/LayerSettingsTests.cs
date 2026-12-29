using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Core.Tests.Operations;

/// <summary>
/// Pages taken into another file keep their layers' settings, so what the original hides stays hidden (#2720).
/// Each result is saved and opened again first.
/// </summary>
public class LayerSettingsTests
{
    [Fact]
    public void ExtractedPage_KeepsHiddenLayerHidden_AndBringsOnlyItsOwnLayers()
    {
        using var source = Layered(["Shown", "Hidden"], config => config["OFF"] = Array(config, 1), secondPage: ["Elsewhere"]);

        using var result = Reopened(PdfDocumentSplitter.ExtractPages(source, [0]));

        Visible(result, 0).Should().Equal(("Shown", true), ("Hidden", false));
        Names(result, Properties(result).GetOptional("OCGs")).Should().Equal("Shown", "Hidden");
    }

    [Fact]
    public void LayersThatAreOffUnlessNamed_StayOff()
    {
        using var source = Layered(["Shown", "Hidden"], config =>
        {
            config.SetName("BaseState", "OFF");
            config["ON"] = Array(config, 0);
        });

        foreach (var part in PdfDocumentSplitter.SplitToSinglePages(source))
        {
            using var result = Reopened(part);
            Visible(result, 0).Should().Equal(("Shown", true), ("Hidden", false));
        }
    }

    [Fact]
    public void Combining_KeepsTheSettingsOfBothFiles()
    {
        using var first = Layered(["A", "B"], config => config["OFF"] = Array(config, 0));
        using var second = Layered(["A", "B"], config => config["OFF"] = Array(config, 1));

        using var result = Reopened(PdfDocumentMerger.Merge([(first, [0]), (second, [0])]));

        Visible(result, 0).Should().Equal(("A", false), ("B", true));
        Visible(result, 1).Should().Equal(("A", true), ("B", false));
    }

    [Fact]
    public void Inserting_IntoAFileWhoseLayersAreOffUnlessNamed_ChangesNeitherFilesLayers()
    {
        using var target = Layered(["Own"], config => config.SetName("BaseState", "OFF"));
        using var source = Layered(["Shown", "Hidden"], config => config["OFF"] = Array(config, 1));

        target.Pages.Insert(1, source.GetPage(1));
        using var result = Reopened(target);

        Visible(result, 0).Should().Equal(("Own", false));
        Visible(result, 1).Should().Equal(("Shown", true), ("Hidden", false));
    }

    [Fact]
    public void APageCopiedTwice_UsesTheSameLayers()
    {
        using var target = PdfDocument.CreateNew();
        target.Pages.AddBlank(100, 100);
        using var source = Layered(["Shown", "Hidden"], config => config["OFF"] = Array(config, 1));

        target.Pages.InsertCopies(0, [source.GetPage(1), source.GetPage(1)]);
        target.Pages.Insert(0, target.GetPage(1));
        using var result = Reopened(target);

        for (var page = 0; page < 3; page++)
            Visible(result, page).Should().Equal(("Shown", true), ("Hidden", false));
        Names(result, Properties(result).GetOptional("OCGs")).Should().Equal("Shown", "Hidden");
    }

    [Fact]
    public void OrderLocksAndPrintRules_NameOnlyTheCopiedLayers()
    {
        using var source = Layered(["A", "B"], config =>
        {
            var groups = Array(config, 0, 1, 2);
            config["Order"] = new PdfArray(groups[0], new PdfArray(new PdfString("Title"), groups[1], groups[2]), new PdfArray(new PdfString("Gone"), groups[2]));
            config["Locked"] = new PdfArray(groups[1], groups[2]);
            config["AS"] = new PdfArray(new PdfDictionary
            {
                ["Event"] = new PdfName("Print"),
                ["Category"] = new PdfArray(new PdfName("Print")),
                ["OCGs"] = groups,
            });
        }, secondPage: ["Elsewhere"]);

        using var result = Reopened(PdfDocumentSplitter.ExtractPages(source, [0]));

        var config = (PdfDictionary)result.Resolve(Properties(result).GetOptional("D")!);
        var order = (PdfArray)result.Resolve(config.GetOptional("Order")!);
        order.Count.Should().Be(2);
        var nested = (PdfArray)result.Resolve(order[1]);
        ((PdfString)nested[0]).Value.Should().Be("Title");
        nested.Count.Should().Be(2);
        Names(result, config.GetOptional("Locked")).Should().Equal("B");
        var rule = (PdfDictionary)result.Resolve(((PdfArray)result.Resolve(config.GetOptional("AS")!))[0]);
        rule.GetDirectNameOrNull("Event").Should().Be("Print");
        Names(result, rule.GetOptional("OCGs")).Should().Equal("A", "B");
    }

    /// <summary>A file whose first page uses the named layers, in order. <paramref name="configure"/> sees all of them in /Groups.</summary>
    private static PdfDocument Layered(string[] firstPage, Action<PdfDictionary> configure, string[]? secondPage = null)
    {
        var document = PdfDocument.CreateNew();
        var groups = new PdfArray();
        foreach (var names in new[] { firstPage, secondPage ?? [] }.Where(names => names.Length > 0))
        {
            var properties = new PdfDictionary();
            foreach (var name in names)
            {
                var group = document.AddIndirectObject(new PdfDictionary { ["Type"] = new PdfName("OCG"), ["Name"] = new PdfString(name) });
                properties[$"L{groups.Count}"] = group;
                groups.Add(group);
            }
            document.Pages.AddBlank(100, 100).Dictionary["Resources"] = new PdfDictionary { ["Properties"] = properties };
        }
        var config = new PdfDictionary { ["Groups"] = groups };
        configure(config);
        config.Remove("Groups");
        document.Catalog["OCProperties"] = new PdfDictionary { ["OCGs"] = groups, ["D"] = config };
        return document;
    }

    private static PdfArray Array(PdfDictionary config, params int[] groups) =>
        new(groups.Select(group => ((PdfArray)config.GetOptional("Groups")!)[group]));

    private static PdfDocument Reopened(PdfDocument document)
    {
        using (document)
            return PdfDocument.Open(document.SaveToBytes());
    }

    private static PdfDictionary Properties(PdfDocument document) =>
        (PdfDictionary)document.Resolve(document.Catalog.GetOptional("OCProperties")!);

    private static IEnumerable<string> Names(PdfDocument document, PdfObject? groups) =>
        ((PdfArray)document.Resolve(groups!)).Select(group => ((PdfDictionary)document.Resolve(group)).GetDirectStringOrNull("Name")!);

    private static List<(string, bool)> Visible(PdfDocument document, int page)
    {
        var resources = (PdfDictionary)document.Resolve(document.GetPage(page + 1).Dictionary.GetOptional("Resources")!);
        var properties = (PdfDictionary)document.Resolve(resources.GetOptional("Properties")!);
        return properties.Select(entry => (
            ((PdfDictionary)document.Resolve(entry.Value)).GetDirectStringOrNull("Name")!,
            OptionalContentVisibility.IsVisibleByDefault(document, entry.Value))).ToList();
    }
}
