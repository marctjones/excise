using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.IO;
using Excise.Core.Redaction;
using Excise.ReferenceTools;
using Excise.RenderTools;
using Excise.Rendering.Verification;
using SkiaSharp;

namespace Excise.Rendering.Tests.Differential.Saving;

/// <summary>
/// Writing a file loses nothing (#2691). A PDF with one of everything is opened and written in every way
/// Excise writes one. qpdf then reads both files, and every value and stream that the original reaches must
/// still be there with the same content, apart from what that way of writing is meant to change. MuPDF must
/// draw the pages the same.
/// </summary>
/// <remarks>
/// The document is always opened from bytes first: what opening replaces in memory is what a save can lose.
/// To check real files the same way, run <c>Excise.RenderTools save-losses</c>.
/// </remarks>
[Trait("Kind", "Oracle")]
public partial class SaveLosesNothingTests
{
    private static readonly Lazy<SaveLossFixture> Plain = new(() => new SaveLossFixture("1.4"));
    private static readonly Lazy<SaveLossFixture> Packed = new(() => new SaveLossFixture("1.7"));

    private static readonly SaveRoute[] Routes =
    [
        .. SaveRoutes.All,
        SaveRoutes.Whole("fill in a field", (document, path) =>
        {
            document.GetAcroForm()!.Fields.Single(f => f.FullName == SaveLossFixture.FieldName).SetValue("Bob");
            document.Save(path);
        }, InFormPage("/Annots[0]"), Plain.Value.FormPage),
        SaveRoutes.Whole("flatten the form", (document, path) =>
        {
            document.FlattenAcroForm();
            document.Save(path);
        }, (change, path) => path.StartsWith("/Root/AcroForm", StringComparison.Ordinal)
            || InFormPage("/Annots", "/Contents", "/Resources")(change, path), Plain.Value.FormPage),
        SaveRoutes.Whole("redact a word", (document, path) =>
        {
            document.RedactText(SaveLossFixture.Secret, new RedactionOptions { KeepAttachments = true });
            document.Save(path);
        }, InFormPage("/Contents"), Plain.Value.FormPage),
        SaveRoutes.Whole("redact an area", (document, path) =>
        {
            document.GetPage(Plain.Value.FormPage + 1).RedactAreaWithReport(new PdfRectangle(5, 45, 95, 62), new RedactionOptions { KeepAttachments = true });
            document.Save(path);
        }, InFormPage("/Contents"), Plain.Value.FormPage),
    ];

    public static TheoryData<string, string> RoutesAndVersions()
    {
        var data = new TheoryData<string, string>();
        foreach (var route in Routes)
        {
            data.Add(route.Name, "1.4");
            data.Add(route.Name, "1.7");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(RoutesAndVersions))]
    public void WritingAFile_KeepsEverythingInIt(string routeName, string version)
    {
        RequireTools();
        var fixture = version == "1.4" ? Plain.Value : Packed.Value;
        var route = Routes.Single(r => r.Name == routeName);
        InDirectory(directory =>
        {
            var original = Path.Combine(directory, "original.pdf");
            File.WriteAllBytes(original, fixture.Bytes);
            var before = PagesAsDrawn(original, null);
            var drawnDifferently = new List<string>();

            var differences = SaveRoutes.Run(route, original, null, directory, written =>
            {
                var after = PagesAsDrawn(written.Path, written.Password);
                var pages = written.Pages ?? Enumerable.Range(0, before.Count).Select(page => (page, page)).ToList();
                foreach (var (from, to) in pages.Where(pair => !route.PagesDrawnDifferently.Contains(pair.Item1)))
                {
                    if (to >= after.Count || after[to] != before[from])
                        drawnDifferently.Add($"page {from + 1}, {fixture.PageNames[from]}");
                }
            });

            differences.Select(d => d.ToString()).Should().BeEmpty("\"{0}\" must keep everything in the file", routeName);
            drawnDifferently.Should().BeEmpty("\"{0}\" must not change how a page looks", routeName);
        });
    }

    /// <summary>A picture that no reader can decode would look the same before and after, and prove nothing.</summary>
    [Fact]
    public void EveryPictureInTheOriginal_IsDrawnByAnotherReader()
    {
        RequireTools();
        InDirectory(directory =>
        {
            var original = Path.Combine(directory, "original.pdf");
            File.WriteAllBytes(original, Plain.Value.Bytes);
            foreach (var page in Plain.Value.PicturePages)
            {
                using var drawn = MutoolReferenceRenderer.RenderPage(original, page + 1, 72);
                var name = Plain.Value.PageNames[page];
                drawn.Should().NotBeNull("MuPDF must draw {0}", name);
                Darkness(drawn!, 25, 50).Should().BeGreaterThan(Darkness(drawn!, 75, 75) + 40, "the stem of the F must show in {0}", name);
            }
        });
    }

    private static int Darkness(SKBitmap picture, int x, int y)
    {
        var pixel = picture.GetPixel(x, y);
        return 255 - (pixel.Red + pixel.Green + pixel.Blue) / 3;
    }

    /// <summary>A checksum of each page as MuPDF draws it.</summary>
    private static List<string> PagesAsDrawn(string pdf, string? password)
    {
        string[] arguments = ["draw", "-q", "-s", "5", "-r", "72", .. password == null ? Array.Empty<string>() : ["-p", password], pdf];
        var run = ReferenceProcess.Run("mutool", arguments, 60_000);
        run.ExitCode.Should().Be(0, "MuPDF must draw every page: {0}", run.Stderr);
        return Checksum().Matches(run.Stdout + run.Stderr).Select(match => match.Groups[1].Value).ToList();
    }

    [GeneratedRegex(@"^page .* \d+ ([0-9a-f]{32})\s*$", RegexOptions.Multiline)]
    private static partial Regex Checksum();

    private static Func<SaveChange, string, bool> InFormPage(params string[] keys)
    {
        var page = $"/Root/Pages/Kids[{Plain.Value.FormPage}]";
        return (_, path) => keys.Any(key => path.StartsWith(page + key, StringComparison.Ordinal));
    }

    private static void RequireTools()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
    }

    private static void InDirectory(Action<string> use)
    {
        var directory = Directory.CreateDirectory(Path.Combine(PrivateTemp.Root, "save-" + Guid.NewGuid().ToString("N"))).FullName;
        try { use(directory); }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
