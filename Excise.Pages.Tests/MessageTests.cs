using System.Buffers.Binary;
using System.Text;
using AwesomeAssertions;
using Xunit;

namespace Excise.Pages.Tests;

public class MessageTests
{
    [Fact]
    public void AMessage_HasTheBytesTheFormatSays()
    {
        using var output = new MemoryStream();
        new Message("""{"ask":"outline"}"""u8.ToArray(), []).Write(output);

        Convert.ToHexString(output.ToArray()).Should().Be("1100000000000000" + "7B2261736B223A226F75746C696E65227D");
    }

    [Fact]
    public void TheProgram_AnswersEachQuestionInOrder_AndEndsWithItsInput()
    {
        using var input = new MemoryStream([.. Bytes("""{"ask":"dance"}"""), .. Bytes("""{"ask":"outline"}"""), .. Bytes("not JSON")]);
        using var output = new MemoryStream();

        Program.Run(input, output, TextWriter.Null).Should().Be(0);

        output.Position = 0;
        ReadError(output).Should().Be("""{"error":"unsupported"}""");
        ReadError(output).Should().Be("""{"error":"failed"}""", "no file is open yet");
        ReadError(output).Should().Be("""{"error":"failed"}""");
        output.Position.Should().Be(output.Length, "standard output carries answers and nothing else");
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(12)]
    public void AnInputThatBreaksOff_EndsTheProgramWithoutAnAnswer(int length)
    {
        using var input = new MemoryStream(Bytes("""{"ask":"outline"}""")[..length]);
        using var output = new MemoryStream();

        Program.Run(input, output, TextWriter.Null).Should().Be(1);

        output.Length.Should().Be(0);
    }

    [Fact]
    public void AQuestionWithGigabytesOfJson_EndsTheProgram()
    {
        using var input = new MemoryStream([0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0]);

        Program.Run(input, Stream.Null, TextWriter.Null).Should().Be(1);
    }

    [Fact]
    public void AFileOverTheLimit_IsPassedOver_SoThatTheQuestionCanBeAnswered()
    {
        using var input = new MemoryStream([.. Bytes("""{"ask":"open","version":1}""", new byte[100_001]), .. Bytes("""{"ask":"outline"}""")]);

        var open = Message.Read(input, maxRestBytes: 100_000)!.Value;
        using var program = new PageProgram(TextWriter.Null);
        Encoding.UTF8.GetString(program.Answer(open).Json.Span).Should().Be("""{"error":"too-large"}""");
        Encoding.UTF8.GetString(Message.Read(input, maxRestBytes: 100_000)!.Value.Json.Span).Should().Be("""{"ask":"outline"}""");
    }

    private static string ReadError(Stream output) =>
        Encoding.UTF8.GetString(Message.Read(output, maxRestBytes: 0)!.Value.Json.Span);

    private static byte[] Bytes(string json, byte[]? rest = null)
    {
        var lengths = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(lengths, json.Length);
        BinaryPrimitives.WriteInt32LittleEndian(lengths.AsSpan(4), rest?.Length ?? 0);
        return [.. lengths, .. Encoding.UTF8.GetBytes(json), .. rest ?? []];
    }
}
