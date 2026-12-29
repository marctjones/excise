using System.Diagnostics;
using System.Text.Json;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Writing;
using Excise.TestSupport;
using Xunit;

namespace Excise.Pages.Tests;

/// <summary>Highlights and notes: docs/PDF.md 2.8 of Rackmac.</summary>
public class ChangeTests
{
    private const string Highlight =
        """{"do":"highlight","mark":"new-1","page":0,"boxes":[[72,60,180,75]],"color":"#ffe600","text":"","when":"2026-12-29T14:05:00Z"}""";
    private const string Note =
        """{"do":"note","mark":"new-2","page":0,"x":300,"y":96,"text":"Is this the old address?","when":"2026-12-29T14:07:30Z","author":"B. Lane"}""";

    [Fact]
    public void Open_SaysWhatCanBeChanged()
    {
        using var program = new Conversation();

        program.Open(Pdf())["changes"].GetRawText().Should().Be("""["highlight","note"]""");
    }

    [Theory]
    [InlineData("password")]
    [InlineData("restrictions")]
    [InlineData("signature")]
    [InlineData("certified")]
    public void AFileThatCannotBeChangedYet_IsForReadingOnly(string kind)
    {
        using var program = new Conversation();

        program.Open(kind switch
        {
            "password" => Locked("reader"),
            "restrictions" => Locked(""),
            "signature" => Signed(certified: false),
            _ => Signed(certified: true),
        }, kind == "password" ? "reader" : "").Json.TryGetProperty("changes", out _).Should().BeFalse(program.Log);

        var refused = program.Change(Highlight);
        refused.Error.Should().Be("failed");
        refused.Fault.Should().Be("0 unsupported");
        program.Change().Error.Should().BeNull("an empty list changes nothing");
        program.Marks().Error.Should().BeNull();
    }

    [Fact]
    public void AHighlightAndANote_AreDrawn_AndListedAsTheyWereGiven()
    {
        using var program = Conversation.About(Pdf());
        var before = program.Picture();

        var answer = program.Change(Highlight, Note);

        answer.Error.Should().BeNull(program.Log);
        answer["pages"].GetRawText().Should().Be("[[612,792],[612,792]]");
        answer["changed"].GetRawText().Should().Be("[0]");
        answer["signatures"].GetString().Should().Be("none");
        program.Picture().Should().NotEqual(before);
        var marks = program.Marks()["marks"].EnumerateArray().ToList();
        marks.Should().HaveCount(2);
        marks[0].GetRawText().Should().Be(
            """{"mark":"new-1","kind":"highlight","boxes":[[72,60,180,75]],"color":"#ffe600","text":"","when":"2026-12-29T14:05:00Z"}""");
        marks[1].GetProperty("mark").GetString().Should().Be("new-2");
        marks[1].GetProperty("kind").GetString().Should().Be("note");
        marks[1].GetProperty("text").GetString().Should().Be("Is this the old address?");
        marks[1].GetProperty("author").GetString().Should().Be("B. Lane");
        marks[1].GetProperty("boxes")[0].EnumerateArray().Take(2).Select(n => n.GetDouble()).Should().Equal(300, 96);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void OnATurnedPage_EverythingIsWhereItWasPut(int rotation)
    {
        using var program = Conversation.About(Pdf($"/Rotate {rotation} /CropBox [20 30 560 700] /UserUnit 2"));
        var before = program.Draw(0, 0.5, 0, 0, 700, 700).Rest;

        program.Change("""{"do":"highlight","mark":"new-1","page":0,"boxes":[[200,300,500,340],[200,350,400,390]],"color":"#00ff00","text":"x"}""").Error.Should().BeNull(program.Log);

        var boxes = program.Marks()["marks"][0].GetProperty("boxes");
        boxes.GetRawText().Should().Be("[[200,300,500,340],[200,350,400,390]]");
        var after = program.Draw(0, 0.5, 0, 0, 700, 700).Rest;
        var changed = Enumerable.Range(0, 700 * 700).Where(i => !after.AsSpan(i * 4, 4).SequenceEqual(before.AsSpan(i * 4, 4))).ToList();
        changed.Should().NotBeEmpty();
        // Half the size; the rounded ends of a highlight stand out by a little.
        changed.Min(i => i % 700).Should().BeInRange(94, 100);
        changed.Max(i => i % 700).Should().BeInRange(249, 256);
        changed.Min(i => i / 700).Should().BeInRange(149, 151);
        changed.Max(i => i / 700).Should().BeInRange(193, 195);

        program.Change("""{"do":"note","mark":"new-1","page":0,"x":200,"y":300,"text":"x"}""").Error.Should().BeNull(program.Log);
        program.Marks()["marks"][0].GetProperty("boxes")[0].EnumerateArray().Take(2).Select(n => Math.Round(n.GetDouble(), 3))
            .Should().Equal(200, 300);
    }

    [Fact]
    public void Undo_IsTheListWithoutItsLast()
    {
        using var program = Conversation.About(Pdf());
        var untouched = program.Picture();
        program.Change(Highlight);
        var highlighted = program.Picture();
        program.Change(Highlight, Note);

        program.Change(Highlight)["changed"].GetRawText().Should().Be("[0]");
        program.Picture().Should().Equal(highlighted);
        program.Change(Highlight)["changed"].GetRawText().Should().Be("[]");

        program.Change()["changed"].GetRawText().Should().Be("[0]");
        program.Picture().Should().Equal(untouched);
        program.Saved().Should().Equal(Pdf(), "without a change every byte stays");
    }

    [Fact]
    public void AListThatGrows_GivesTheSameFile_AsTheListFromTheStart()
    {
        string[] list = [Highlight, Note, """{"do":"set-mark","mark":"9-0","text":"New words"}""", """{"do":"remove-mark","mark":"new-1"}"""];
        using var step = Conversation.About(WithMarks());
        using var whole = Conversation.About(WithMarks());

        for (var i = 1; i <= list.Length; i++)
        {
            step.Change(list[..i]).Error.Should().BeNull(step.Log);
            step.Saved();
        }
        whole.Change(list);

        step.Saved().Should().Equal(whole.Saved(), "no clock and no chance has a part in it, and saving changes nothing");
        step.Marks().Json.GetRawText().Should().Be(whole.Marks().Json.GetRawText());
    }

    [Theory]
    [InlineData("""{"do":"note","mark":"new-3","page":2,"x":1,"y":1,"text":""}""", "2 no-such-page")]
    [InlineData("""{"do":"note","mark":"new-3","page":-1,"x":1,"y":1,"text":""}""", "2 no-such-page")]
    [InlineData("""{"do":"set-mark","mark":"99-0","text":""}""", "2 no-such-mark")]
    [InlineData("""{"do":"remove-mark","mark":"new-7"}""", "2 no-such-mark")]
    [InlineData("""{"do":"remove-mark","mark":"5-0"}""", "2 no-such-mark")]
    [InlineData("""{"do":"remove-mark","mark":"p0-9"}""", "2 no-such-mark")]
    [InlineData("""{"do":"fill","field":"a","value":"b"}""", "2 unsupported")]
    [InlineData("""{"do":"note","mark":"new-2","page":0,"x":1,"y":1,"text":""}""", "2")]
    [InlineData("""{"do":"note","mark":"mine","page":0,"x":1,"y":1,"text":""}""", "2")]
    [InlineData("""{"do":"note","mark":"new-3","page":0,"x":1e300,"y":1,"text":""}""", "2")]
    [InlineData("""{"do":"note","mark":"new-3","page":0,"x":1,"y":1,"text":"","when":"yesterday"}""", "2")]
    [InlineData("""{"do":"highlight","mark":"new-3","page":0,"boxes":[],"text":""}""", "2")]
    [InlineData("""{"do":"highlight","mark":"new-3","page":0,"boxes":[[9,9,1,1]],"text":""}""", "2")]
    [InlineData("""{"do":"highlight","mark":"new-3","page":0,"boxes":[[1,1,9,9]],"text":"","color":"red"}""", "2")]
    [InlineData("7", "2")]
    public void AllOrNothing(string wrong, string fault)
    {
        using var program = Conversation.About(Pdf());
        program.Change(Highlight);
        var before = (Picture: program.Picture(), Saved: program.Saved());

        var answer = program.Change(Highlight, Note, wrong);

        answer.Error.Should().Be("failed");
        answer.Fault.Should().Be(fault);
        program.MarkNames().Should().Equal("new-1");
        program.Picture().Should().Equal(before.Picture);
        program.Saved().Should().Equal(before.Saved);
        program.Change(Highlight, Note).Error.Should().BeNull();
        program.MarkNames().Should().Equal("new-1", "new-2");
    }

    [Fact]
    public void ATextThatIsTooLong_IsRefused_AndTheLongestIsKeptWhole()
    {
        using var program = Conversation.About(Pdf());
        string NoteWith(string text) => $$"""{"do":"note","mark":"new-1","page":0,"x":9,"y":9,"text":{{JsonSerializer.Serialize(text)}}}""";
        var longest = string.Concat(Enumerable.Repeat("\U0001F600", 100_000));

        program.Change(NoteWith(longest + "x")).Fault.Should().Be("0 too-long");
        program.Change(NoteWith(longest)).Error.Should().BeNull();

        using var again = Conversation.About(program.Saved());
        again.Marks()["marks"][0].GetProperty("text").GetString().Should().Be(longest);
    }

    [Fact]
    public void TheFilesOwnMarks_HaveTheSameNamesEachTime()
    {
        using var program = Conversation.About(WithMarks());
        using var again = Conversation.About(WithMarks());

        program.MarkNames().Should().Equal("8-0", "9-0", "10-0", "p0-4", "p0-5", "12-0");
        again.MarkNames().Should().Equal(program.MarkNames());
        program.Marks()["marks"].EnumerateArray().Select(mark => mark.GetProperty("kind").GetString())
            .Should().Equal("highlight", "note", "note", "underline", "strike", "other");

        program.Change("""{"do":"remove-mark","mark":"p0-4"}""", """{"do":"set-mark","mark":"p0-5","text":"Gone too"}""").Error.Should().BeNull(program.Log);
        program.MarkNames().Should().Equal("8-0", "9-0", "10-0", "p0-5", "12-0");
        program.Marks()["marks"][3].GetProperty("text").GetString().Should().Be("Gone too");
    }

    [Fact]
    public void AnAnswer_NamesTheMarkItIsFor()
    {
        using var program = Conversation.About(WithMarks());
        string?[] Answered() => [.. program.Marks()["marks"].EnumerateArray()
            .Select(mark => mark.TryGetProperty("reply-to", out var other) ? other.GetString() : null)];

        Answered().Should().Equal(null, null, "9-0", null, null, null);

        program.Change("""{"do":"remove-mark","mark":"10-0"}""").Error.Should().BeNull(program.Log);
        Answered().Should().AllBe(null);
    }

    [Theory]
    [InlineData("/IRT 9 0 R", null)]
    [InlineData("/IRT 10 0 R", "10-0")]
    [InlineData("/IRT 13 0 R", null)]
    [InlineData("/IRT (some name)", null)]
    public void AnAnswerToWhatIsNotListed_IsAMarkLikeAnyOther(string entry, string? expected)
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page("/Annots [9 0 R 10 0 R 13 0 R]"));
        pdf.Set(9, $"<< /Type /Annot /Subtype /Text /Rect [300 700 318 718] {entry} /Contents (An answer) >>");
        pdf.Set(10, "<< /Type /Annot /Subtype /Text /Rect [300 700 318 718] /Contents (Listed after its answer) >>");
        pdf.Set(13, "<< /Type /Annot /Subtype /Text /F 2 /Rect [72 300 90 318] /Contents (Hidden) >>");
        using var program = Conversation.About(pdf.Build());

        var first = program.Marks()["marks"][0];

        first.GetProperty("mark").GetString().Should().Be("9-0");
        (first.TryGetProperty("reply-to", out var other) ? other.GetString() : null).Should().Be(expected);
    }

    [Fact]
    public void AMarkThatIsTakenOut_TakesItsAnswersWithIt_AndLeavesNoWordsBehind()
    {
        using var program = Conversation.About(WithMarks());

        program.Change("""{"do":"remove-mark","mark":"9-0"}""").Error.Should().BeNull(program.Log);

        program.MarkNames().Should().Equal("8-0", "p0-4", "p0-5", "12-0");
        var saved = Everything(program.Saved());
        saved.Should().NotContain("First words").And.NotContain("An answer").And.Contain("On a line");
    }

    [Fact]
    public void ANewText_TakesThePlaceOfTheOldOne_Everywhere()
    {
        using var program = Conversation.About(WithMarks());

        program.Change("""{"do":"set-mark","mark":"9-0","text":"Second words","color":"#0000ff","when":"2026-12-30T08:00:00Z"}""").Error.Should().BeNull(program.Log);

        var mark = program.Marks()["marks"][1];
        mark.GetProperty("text").GetString().Should().Be("Second words");
        mark.GetProperty("color").GetString().Should().Be("#0000ff");
        mark.GetProperty("when").GetString().Should().Be("2026-12-30T08:00:00Z");
        mark.GetProperty("author").GetString().Should().Be("Ann");
        Everything(program.Saved()).Should().NotContain("First words").And.Contain("Second words");
    }

    [Fact]
    public void ALockedMark_IsReadOnly_AndOtherKindsCanOnlyBeTakenOut()
    {
        using var program = Conversation.About(WithMarks());

        program.Change("""{"do":"set-mark","mark":"8-0","text":"x"}""").Fault.Should().Be("0 read-only");
        program.Change("""{"do":"remove-mark","mark":"8-0"}""").Fault.Should().Be("0 read-only");
        program.Change("""{"do":"set-mark","mark":"12-0","text":"x"}""").Fault.Should().Be("0 unsupported");
        program.Change("""{"do":"remove-mark","mark":"12-0"}""").Error.Should().BeNull();
    }

    [Fact]
    public void NothingGoesIntoTheFile_ThatTheCallerDidNotSay()
    {
        using var program = Conversation.About(Pdf());
        program.Change("""{"do":"highlight","mark":"new-1","page":0,"boxes":[[72,60,180,75]],"text":"a"}""",
            """{"do":"note","mark":"new-2","page":1,"x":300,"y":96,"text":"b"}""");

        using var document = PdfDocument.Open(program.Saved());

        foreach (var annotation in new[] { 1, 2 }.SelectMany(page => document.GetPage(page).GetAnnotations()))
            foreach (var key in new[] { "T", "M", "NM", "CreationDate" })
                annotation.RawDictionary.ContainsKey(key).Should().BeFalse(key);
        var all = Everything(program.Saved());
        all.Should().NotContain(Environment.UserName + ")").And.NotContain(Environment.MachineName).And.NotContain("new-1");
        all.Should().NotContain("(D:").And.NotContain("Producer");
    }

    [Fact]
    public void OtherPrograms_ReadTheSavedFile()
    {
        using var program = Conversation.About(Pdf());
        program.Change(Highlight, Note);

        var (annotations, text) = InAFile(program.Saved(), path => (
            Run("mutool", "show", path, "pages/1/Annots/1", "pages/1/Annots/2", "pages/1/Annots/3"),
            Run("mutool", "draw", "-q", "-F", "txt", path)));

        annotations.Should().Contain("/Highlight").And.Contain("/Popup").And.Contain("Is this the old address?")
            .And.Contain("D:20261229140500").And.Contain("B. Lane");
        text.Should().Contain("Ordinary page text");
    }

    [Fact]
    public void TheSavedFile_OpensAsAFileOfItsOwn()
    {
        using var program = Conversation.About(Pdf());
        program.Change(Highlight, Note);

        using var again = Conversation.About(program.Saved());

        again.Picture().Should().Equal(program.Picture());
        again.MarkNames().Should().HaveCount(2).And.NotContain(name => name!.StartsWith("new-", StringComparison.Ordinal));
        var name = again.MarkNames()[1];
        again.Change($$"""{"do":"remove-mark","mark":"{{name}}"}""").Error.Should().BeNull();
        again.MarkNames().Should().ContainSingle();
    }

    /// <summary>All that is in the file, as another program unpacks it, and its bytes as they are.</summary>
    private static string Everything(byte[] file) => InAFile(file, path =>
    {
        var unpacked = path + ".unpacked";
        try
        {
            Run("mutool", "clean", "-d", path, unpacked);
            return RawPdf.Text(File.ReadAllBytes(unpacked)) + RawPdf.Text(file);
        }
        finally
        {
            File.Delete(unpacked);
        }
    });

    private static T InAFile<T>(byte[] file, Func<string, T> use)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-pages-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(path, file);
            return use(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string Run(string program, params string[] arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            process.ExitCode.Should().Be(0);
            return output;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            OracleTools.Require(false, $"{program} not installed");
            throw;
        }
    }

    private static byte[] Pdf(string entries = "")
    {
        // With an ID; a file without one gets a random one when it is written.
        var pdf = new RawPdf { Trailer = "/ID [<0102> <0102>]" };
        pdf.Set(2, "<< /Type /Pages /Kids [3 0 R 7 0 R] /Count 2 >>");
        pdf.Set(3, RawPdf.Page(entries));
        pdf.Set(7, RawPdf.Page());
        return pdf.Build();
    }

    private static byte[] WithMarks()
    {
        var pdf = new RawPdf { Trailer = "/ID [<0102> <0102>]" };
        pdf.Set(3, RawPdf.Page("""
            /Annots [<< /Type /Annot /Subtype /Link /Rect [72 600 200 620] /A << /S /URI /URI (https://example.org) >> >> 8 0 R 9 0 R 10 0 R
              << /Type /Annot /Subtype /Underline /Rect [72 500 200 520] /QuadPoints [72 520 200 520 72 500 200 500] /Contents (On a line) >>
              << /Type /Annot /Subtype /StrikeOut /Rect [72 460 200 480] /QuadPoints [72 480 200 480 72 460 200 460] /Contents (Struck) >>
              11 0 R 12 0 R 13 0 R]
            """));
        pdf.Set(8, "<< /Type /Annot /Subtype /Highlight /F 128 /C [1 1 0] /Rect [72 700 200 720] /QuadPoints [72 720 200 720 72 700 200 700] /Contents (Locked) >>");
        pdf.Set(9, "<< /Type /Annot /Subtype /Text /Rect [300 700 318 718] /T (Ann) /Contents (First words) /RC (<body><p>First words</p></body>) /Popup 11 0 R >>");
        pdf.Set(10, "<< /Type /Annot /Subtype /Text /Rect [300 700 318 718] /IRT 9 0 R /T (Ben) /Contents (An answer) >>");
        pdf.Set(11, "<< /Type /Annot /Subtype /Popup /Rect [320 600 500 700] /Parent 9 0 R /Contents (First words) >>");
        pdf.Set(12, "<< /Type /Annot /Subtype /Square /Rect [72 400 200 420] /C [1 0 0] /Contents (A frame) >>");
        pdf.Set(13, "<< /Type /Annot /Subtype /Text /F 2 /Rect [72 300 90 318] /Contents (Hidden) >>");
        return pdf.Build();
    }

    private static byte[] Signed(bool certified)
    {
        var pdf = new RawPdf();
        pdf.Set(1, $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /SigFlags 3 /Fields [8 0 R] >> {(certified ? "/Perms << /DocMDP 9 0 R >>" : "")} >>");
        pdf.Set(3, RawPdf.Page("/Annots [8 0 R]"));
        pdf.Set(8, "<< /Type /Annot /Subtype /Widget /FT /Sig /T (Signature) /Rect [0 0 0 0] /V 9 0 R /P 3 0 R >>");
        pdf.Set(9, "<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /Name (Ann) /ByteRange [0 10 20 10] /Contents <00> >>");
        return pdf.Build();
    }

    private static byte[] Locked(string user)
    {
        using var document = PdfDocument.Open(Pdf());
        using var file = new MemoryStream();
        new PdfDocumentWriter(document, new PdfEncryptionOptions { UserPassword = user, OwnerPassword = "owner", Permissions = -4 & ~16 })
            .Write(file);
        return file.ToArray();
    }
}
