using AwesomeAssertions;
using Excise.App.Services;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>#2097 (SEC-002): what the URL opener will hand to the OS. Nothing is launched.</summary>
public class UrlOpenerTests
{
    [Theory]
    [InlineData("https://example.com/a?b=1&c=2", "https://example.com/a?b=1&c=2")]
    [InlineData("http://example.com", "http://example.com/")]
    [InlineData("mailto:someone@example.com", "mailto:someone@example.com")]
    [InlineData("  https://example.com/x  ", "https://example.com/x")]
    public void AllowedLinks_AreOpenedAsTheParsedAbsoluteUri(string input, string expected) =>
        UrlOpener.ToOpenableTarget(input).Should().Be(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.com/x")]
    [InlineData("calc.exe")]
    [InlineData("/Applications/Calculator.app")]
    [InlineData("C:\\Windows\\System32\\calc.exe")]
    [InlineData("\\\\server\\share\\x")]
    [InlineData("not a url & calc.exe")]
    public void Everything_Else_IsRefused(string? input) =>
        UrlOpener.ToOpenableTarget(input).Should().BeNull();

    [Fact]
    public void ShellMetacharactersInAnAllowedLink_StayInsideOneArgument()
    {
        // The old Windows fallback was `cmd /c start {url}`, where this ampersand began a second command.
        var target = UrlOpener.ToOpenableTarget("https://a.example/&calc.exe");
        target.Should().Be("https://a.example/&calc.exe", "the value is a single URI string handed over as one process argument, with no shell to interpret the ampersand");
    }
}
