using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Workspace;
using Excise.Core.Document;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// The test bench for opening files: every file listed in <c>tests/file-types</c> is opened the way File &gt; Open
/// does it, and must show what the list says. <c>tests/file-types/README.md</c> explains the list, where the files
/// come from and how to add one. What a format can hold is tested beside its reader; this is about the way in.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class OpenEveryFileTypeTests : IDisposable
{
    private const string Files = "tests/file-types/files", Found = "test-pdfs/file-types";

    /// <summary>The four quarters of the sample picture: top left, top right, bottom left, bottom right.</summary>
    private static readonly Dictionary<string, SKColor[]> Quarters = new()
    {
        ["color"] = [new(220, 40, 40), new(40, 160, 60), new(40, 70, 200), new(240, 210, 40)],
        ["see-through"] = [new(220, 40, 40), new(40, 160, 60), new(40, 70, 200), SKColors.White],
        ["gray"] = [new(0, 0, 0), new(90, 90, 90), new(170, 170, 170), SKColors.White],
        ["bilevel"] = [SKColors.Black, SKColors.White, SKColors.White, SKColors.Black],
    };

    private readonly string _dir = Directory.CreateTempSubdirectory("excise-filetypes-").FullName;
    private readonly Dialogs _dialogs = new();
    private readonly RecordingFilePicker _picker = new();

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* best effort */ }
    }

    private sealed class Dialogs : IUserDialogService
    {
        public string? Password { get; set; }
        public List<string> Shown { get; } = [];

        public Task ShowMessageAsync(string title, string message)
        {
            Shown.Add($"{title}: {message}");
            return Task.CompletedTask;
        }

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            Shown.Add($"{title}: {message}");
            return Task.FromResult(false);
        }

        public Task<string?> PromptPasswordAsync(string title, string message)
        {
            if (Password == null)
                Shown.Add($"{title}: {message}");
            var password = Password;
            Password = null; // asked again, it was wrong
            return Task.FromResult(password);
        }
    }

    /// <summary>One line of the list.</summary>
    private sealed record Sample(string File, int Pages, string? Text, string? Look, IReadOnlyDictionary<string, string> More, string? Refused)
    {
        public static Sample Parse(string line)
        {
            var cells = line.Split('\t');
            string? Cell(int i) => cells[i] == "-" ? null : cells[i];
            var more = (Cell(4) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1]);
            return new Sample(cells[0], int.Parse(cells[1], CultureInfo.InvariantCulture), Cell(2), Cell(3), more, Cell(5));
        }
    }

    private static List<Sample> List(string name) =>
        File.ReadLines(TestRepoLayout.FindFile("tests/file-types", name)!)
            .Where(line => line.Length > 0 && line[0] != '#').Select(Sample.Parse).ToList();

    public static TheoryData<string> Listed() => [.. List("files.tsv").Select(s => s.File)];

    public static TheoryData<string> ListedFound() => [.. List("found.tsv").Select(s => s.File)];

    [FixedAvaloniaTheory(Timeout = 60000)]
    [MemberData(nameof(Listed))]
    public Task AFile_Opens(string file) => OpenAsync(List("files.tsv").Single(s => s.File == file), Files);

    /// <summary>Files that others made and that don't belong in the repository: <c>scripts/corpus.sh fetch file-types</c>.</summary>
    [FixedAvaloniaTheory(Timeout = 120000)]
    [MemberData(nameof(ListedFound))]
    public Task AFoundFile_Opens(string file)
    {
        Assert.SkipWhen(TestRepoLayout.FindFile(Found, file) == null, TestRepoLayout.AbsenceReason("file-types corpus", $"{Found}/{file}"));
        return OpenAsync(List("found.tsv").Single(s => s.File == file), Found);
    }

    [Fact]
    public void EveryKindOfFile_ThatOpenOffers_IsInTheList()
    {
        var offered = FilePickerFilters.Openable.Patterns.Select(p => p.TrimStart('*'));
        var opened = List("files.tsv").Where(s => s.Refused == null).Select(s => Path.GetExtension(s.File).ToLowerInvariant());
        offered.Except(opened).Should().BeEmpty("each needs a sample file in tests/file-types/files.tsv");
    }

    /// <summary>Half a file, no file and another kind of file open or are refused in words. Nothing is left behind.</summary>
    [FixedAvaloniaTheory(Timeout = 120000)]
    [MemberData(nameof(Offered))]
    public async Task ADamagedFile_OpensOrIsExplained(string extension)
    {
        var sample = List("files.tsv").First(s => s.Refused == null && Path.GetExtension(s.File).Equals(extension, StringComparison.OrdinalIgnoreCase));
        var whole = await File.ReadAllBytesAsync(TestRepoLayout.FindFile(Files, sample.File)!);
        foreach (var (name, bytes) in new (string, byte[])[]
                 {
                     ("half", whole[..(whole.Length / 2)]), ("start", whole[..Math.Min(16, whole.Length)]), ("empty", []), ("other", "Only a note."u8.ToArray()),
                 })
        {
            var path = Path.Combine(_dir, name + extension);
            await File.WriteAllBytesAsync(path, bytes);
            _dialogs.Shown.Clear();
            using var harness = new MultiDocumentSessionTests.Harness(_picker, _dialogs);
            var session = harness.OpenWindow();
            await harness.Workspace.OpenDocumentsAsync([path], session);

            if (session.ViewModel.IsDocumentLoaded)
            {
                name.Should().Be("half", "there is nothing to show in the others");
                session.ViewModel.TotalPages.Should().BePositive();
            }
            else
            {
                _dialogs.Shown.Should().ContainSingle($"{name}{extension} must be refused once").Which.Should().Contain(name + extension);
            }
            (await File.ReadAllBytesAsync(path)).Should().Equal(bytes);
        }
    }

    public static TheoryData<string> Offered() => [.. FilePickerFilters.Openable.Patterns.Select(p => p.TrimStart('*'))];

    private async Task OpenAsync(Sample sample, string folder)
    {
        var path = Copy(sample.File, folder);
        foreach (var beside in sample.More.GetValueOrDefault("with", "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            Copy(beside, folder);
        _dialogs.Password = sample.More.GetValueOrDefault("password");
        var original = await File.ReadAllBytesAsync(path);
        using var harness = new MultiDocumentSessionTests.Harness(_picker, _dialogs);
        var session = harness.OpenWindow();
        var vm = session.ViewModel;

        await harness.Workspace.OpenDocumentsAsync([path], session);

        (await File.ReadAllBytesAsync(path)).Should().Equal(original, "opening never writes to the file");
        if (sample.Refused != null)
        {
            vm.IsDocumentLoaded.Should().BeFalse();
            _dialogs.Shown.Should().ContainSingle().Which.Should().Contain(sample.Refused);
            return;
        }

        _dialogs.Shown.Should().BeEmpty();
        vm.IsDocumentLoaded.Should().BeTrue();
        vm.DocumentName.Should().Be(sample.More.GetValueOrDefault("shows") ?? Path.GetFileName(path));
        vm.TotalPages.Should().Be(sample.Pages);
        PageFiles.KindOf(path)?.CountPages(path).Should().Be(sample.Pages, "Insert Pages and Combine Files count them this way");
        var document = vm.PdfCoreDocument!;
        ShouldRead(document, sample.Text);
        ShouldLook(document, sample.Look, folder);

        if (sample.More.GetValueOrDefault("field")?.Split(':', 2) is [var field, var answer])
        {
            document.GetAcroForm()!.FindField(field)!.Value.Should().Be(answer);
            return;
        }
        vm.HasUnsavedDocumentChanges.Should().BeFalse("opening is not an edit");
        if (OpenedImage.IsNeededFor(path))
            await SaveAsPdfAsync(vm, sample, original, path);
    }

    /// <summary>A file that is not a PDF is saved as a new one, which qpdf reads.</summary>
    private async Task SaveAsPdfAsync(MainWindowViewModel vm, Sample sample, byte[] original, string path)
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        vm.SaveButtonText.Should().Be("Save as PDF");
        var pdf = Path.Combine(_dir, "saved.pdf");
        _picker.WillSave(pdf);
        await vm.SaveFileCommand.Execute();
        var check = QpdfReferenceTool.Check(pdf)!.Value;
        check.Success.Should().BeTrue(check.Output);
        QpdfReferenceTool.PageCount(pdf).Should().Be(sample.Pages);
        (await File.ReadAllBytesAsync(path)).Should().Equal(original, "saving makes a new file");
        using var saved = PdfDocument.Open(pdf);
        ShouldRead(saved, sample.Text);
    }

    private string Copy(string file, string folder)
    {
        var path = Path.Combine(_dir, Path.GetFileName(file));
        File.Copy(TestRepoLayout.FindFile(folder, file)!, path);
        File.SetAttributes(path, FileAttributes.Normal);
        return path;
    }

    /// <summary>The words of page 1, page 2 and so on, with | between them.</summary>
    private static void ShouldRead(PdfDocument document, string? text)
    {
        var pages = text?.Split('|') ?? [];
        for (var i = 0; i < pages.Length; i++)
            string.Join(' ', document.GetPage(i + 1).Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Should().Contain(pages[i]);
    }

    private static void ShouldLook(PdfDocument document, string? look, string folder)
    {
        if (look == null)
            return;
        using var drawn = Draw(document);
        if (look == "drawn")
        {
            drawn.Pixels.Distinct().Skip(1).Should().NotBeEmpty("a page of one color shows nothing");
        }
        else if (look.StartsWith("like:", StringComparison.Ordinal))
        {
            using var other = PageFiles.ToDocument(TestRepoLayout.FindFile(folder, look[5..])!)!;
            using var expected = Draw(other);
            (drawn.Width, drawn.Height).Should().Be((expected.Width, expected.Height));
            drawn.Pixels.Zip(expected.Pixels, Difference).Average().Should().BeLessThan(12);
        }
        else
        {
            var parts = look.Split('@');
            var box = parts.Length == 1 ? [0, 0, 1, 1] : parts[1].Split(',').Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray();
            for (var i = 0; i < 4; i++)
            {
                var x = box[0] + ((box[2] - box[0]) * (0.25 + (0.5 * (i % 2))));
                var y = box[1] + ((box[3] - box[1]) * (0.25 + (0.5 * (i / 2))));
                var color = drawn.GetPixel((int)(x * drawn.Width), (int)(y * drawn.Height));
                Difference(color, Quarters[parts[0]][i]).Should().BeLessThan(30, $"quarter {i + 1} is {color} and should be {Quarters[parts[0]][i]}");
            }
        }
    }

    private static SKBitmap Draw(PdfDocument document) => new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 96 });

    private static int Difference(SKColor a, SKColor b) =>
        Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));
}
