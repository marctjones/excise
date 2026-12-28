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
    [InlineData("mailto:someone@example.com?subject=Hi&attach=/tmp/secret&cc=a@b.c",
        "mailto:someone@example.com?subject=Hi&cc=a@b.c")]
    [InlineData("mailto:someone@example.com?SUBJECT=Hi&Attach=/tmp/x&ATTACHMENT=y",
        "mailto:someone@example.com?SUBJECT=Hi")]
    [InlineData("mailto:someone@example.com?%61ttach=/tmp/x&body=Hello",
        "mailto:someone@example.com?body=Hello")]
    // Several addresses before the "?" are valid (RFC 6068); .NET takes only one there.
    [InlineData("mailto:a@example.com,", "mailto:a@example.com")]
    [InlineData("mailto:a@example.com,b@example.com", "mailto:a@example.com?to=b@example.com")]
    [InlineData(" MAILTO:a@example.com, b+c&d@example.com;%20e@example.com,?cc=f@example.com&attach=/tmp/x",
        "mailto:a@example.com?to=b%2Bc%26d@example.com,e@example.com&cc=f@example.com")]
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
    [InlineData("mailto:a@example.com,b@")]
    [InlineData("mailto:a@example.com,nobody")]
    [InlineData("mailto:a@b@example.com,c@example.com")]
    [InlineData("mailto:a@example.com,b@example.com%0D%0ACc:c@example.com")]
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

/// <summary>#2474: links and the help file go to the OS through Avalonia's launcher.</summary>
public class UrlOpenerLaunchTests
{
    [Fact]
    public async Task AnAllowedLink_GoesToTheLauncherAsTheParsedUri()
    {
        var launcher = new RecordingLauncher();
        (await UrlOpener.OpenAsync("  https://a.example/x?y=1&z=2 ", launcher)).Should().BeTrue();
        launcher.Uris.Should().ContainSingle().Which.AbsoluteUri.Should().Be("https://a.example/x?y=1&z=2");
    }

    [Fact]
    public async Task AMailtoLink_HandsTheLauncherOnlyTheAllowedParameters()
    {
        var launcher = new RecordingLauncher();
        (await UrlOpener.OpenAsync(
            "mailto:someone@example.com?subject=Hi&Attach=/tmp/secret&cc=copy@example.com",
            launcher)).Should().BeTrue();
        launcher.Uris.Should().ContainSingle().Which.OriginalString.Should()
            .Be("mailto:someone@example.com?subject=Hi&cc=copy@example.com");
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    [InlineData("calc.exe")]
    public async Task ARefusedLink_NeverReachesTheLauncher(string url)
    {
        var launcher = new RecordingLauncher();
        (await UrlOpener.OpenAsync(url, launcher)).Should().BeFalse();
        launcher.Uris.Should().BeEmpty();
        launcher.Files.Should().BeEmpty();
    }

    [Fact]
    public async Task ALauncherThatThrows_ReportsNotOpened()
    {
        (await UrlOpener.OpenAsync("https://a.example/", new RecordingLauncher { Throw = true })).Should().BeFalse();
    }

    private sealed class RecordingLauncher : global::Avalonia.Platform.Storage.ILauncher
    {
        public List<Uri> Uris { get; } = [];
        public List<string> Files { get; } = [];
        public bool Throw { get; init; }

        public Task<bool> LaunchUriAsync(Uri uri)
        {
            if (Throw)
                throw new InvalidOperationException("no handler");
            Uris.Add(uri);
            return Task.FromResult(true);
        }

        public Task<bool> LaunchFileAsync(global::Avalonia.Platform.Storage.IStorageItem storageItem)
        {
            Files.Add(storageItem.Name);
            return Task.FromResult(true);
        }
    }
}
