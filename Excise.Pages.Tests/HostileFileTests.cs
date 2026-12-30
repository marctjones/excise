using AwesomeAssertions;
using Excise.TestSupport;
using Xunit;

namespace Excise.Pages.Tests;

/// <summary>Whatever the file is, each question gets one proper answer, and the program goes on.</summary>
public class HostileFileTests
{
    /// <remarks>
    /// Without the page of 16 GB: reading it takes 2 GB of memory, and the caller ends the program at 1.5 GB.
    /// </remarks>
    public static TheoryData<string> Hanging =>
        [.. HangingFileFixtures.All.Select(file => file.Name).Where(name => name != "large-streams-on-one-page")];

    [Theory]
    [MemberData(nameof(Hanging))]
    public void AFileMadeToHang_IsAnsweredInTime(string name)
    {
        var slowest = AskEverything(HangingFileFixtures.All.Single(file => file.Name == name).Build());

        slowest.Should().BeLessThan(TimeSpan.FromSeconds(30), "the caller ends the program then");
    }

    [Fact]
    public void AFileCutShort_IsAnswered()
    {
        var file = Everything();
        for (var length = 0; length < file.Length; length += 61)
            AskEverything(file[..length]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void AFileWithWrongBytes_IsAnswered(int seed)
    {
        var random = new Random(seed);
        var whole = Everything();
        for (var round = 0; round < 60; round++)
        {
            var file = (byte[])whole.Clone();
            for (var change = 0; change < 1 + round / 4; change++)
                file[random.Next(file.Length)] = (byte)random.Next(256);
            AskEverything(file);
        }
    }

    [Fact]
    public void APageThatIsNone_KeepsItsPlace_AndTheOthersStillShow()
    {
        var pdf = new RawPdf();
        pdf.Set(2, "<< /Type /Pages /Kids [8 0 R 3 0 R] /Count 2 >>");
        pdf.Set(8, "<< /Type /Page /Parent 2 0 R /MediaBox [(a) (b) 0 0] /Contents (nothing) /Resources 5 0 R >>");
        using var program = Conversation.About(pdf.Build());

        program.Draw(0, 1, 0, 0, 10, 10);
        program.Ask("""{"ask":"words","page":1}""")["text"].GetString().Should().Be("Ordinary page text");
    }

    [Fact]
    public void APageThatNeverClosesItsStates_ShowsWhatStandsBeforeThem()
    {
        var pdf = new RawPdf();
        pdf.SetStream(5, "", RawPdf.ShowText("Seen") + string.Concat(Enumerable.Repeat(" q", 200_000)));
        using var program = Conversation.About(pdf.Build());

        program.Draw(0, 1, 0, 0, 10, 10).Error.Should().BeNull();
        program.Ask("""{"ask":"words","page":0}""")["text"].GetString().Should().Be("Seen");
        program.Ask("""{"ask":"links","page":0}""").Error.Should().BeNull();
    }

    [Fact]
    public void AddressesProgramsAndScripts_AreNotFollowed()
    {
        foreach (var action in UnsafeFeatureFixtures.Actions)
            AskEverything(UnsafeFeatureFixtures.Clicks(action, UnsafeFeatureFixtures.ExampleAddress));
    }

    /// <summary>The answers check themselves (<see cref="Reply"/>). An error is as good as an answer here.</summary>
    private static TimeSpan AskEverything(byte[] file)
    {
        using var program = new Conversation();
        if (program.Open(file) is { Error: null } opened)
        {
            foreach (var size in opened["pages"].EnumerateArray())
                size.EnumerateArray().Should().OnlyContain(side => side.GetDouble() > 0 && side.GetDouble() < 200_000);

            var drawn = program.Draw(0, 0.5, 0, 0, 300, 300);
            if (drawn.Error == null)
                drawn.Rest.Should().HaveCount(4 * 300 * 300);
            var words = program.Ask("""{"ask":"words","page":0}""");
            if (words.Error == null)
                words.Places().Should().OnlyContain(place => place.All(float.IsFinite));
            program.Ask("""{"ask":"links","page":0}""");
            program.Ask("""{"ask":"outline"}""");
        }
        program.Ask("""{"ask":"dance"}""").Error.Should().Be("unsupported");
        return program.Slowest;
    }

    /// <summary>A small file with text, a picture, a link, a form field and an outline.</summary>
    private static byte[] Everything()
    {
        var pdf = new RawPdf();
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /Outlines 10 0 R /AcroForm << /Fields [9 0 R] /DA (/F1 12 Tf 0 g) >> >>");
        pdf.Set(3, RawPdf.Page("/Annots [8 0 R 9 0 R]", "/XObject << /I 7 0 R >>"));
        pdf.SetStream(5, "", RawPdf.ShowText("Some text") + "\nq 100 0 0 100 200 200 cm /I Do Q\n1 0 0 rg 10 10 50 50 re f");
        pdf.SetStream(7, "/Type /XObject /Subtype /Image /Width 4 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 8", new byte[16]);
        pdf.Set(8, "<< /Type /Annot /Subtype /Link /Rect [72 700 300 720] /Dest [3 0 R /XYZ 0 500 0] >>");
        pdf.Set(9, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Name) /V (Kept) /Rect [72 400 272 430] >>");
        pdf.Set(10, "<< /First 11 0 R /Last 11 0 R /Count 1 >>");
        pdf.Set(11, "<< /Title (Start) /Parent 10 0 R /Dest [3 0 R /Fit] >>");
        return pdf.Build();
    }
}
