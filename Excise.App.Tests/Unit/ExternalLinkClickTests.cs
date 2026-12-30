using Excise.App.Tests.Utilities;
using Excise.Signatures;
using AwesomeAssertions;
using System.Reactive.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Excise.App.Services;
using Excise.App.ViewModels;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// #625: external link clicks must confirm before navigating (PDFs are a
/// phishing vector) and must never reach the confirm dialog — let alone a
/// real browser-open call — for a disallowed URI scheme. These tests cover
/// exactly the security-relevant branches (scheme gating, confirmation
/// gating, dangerous-action refusal messaging) without ever exercising the
/// real "open the browser" side effect: the "user confirms an allowlisted
/// link" path calls <see cref="Excise.App.Services.UrlOpener"/> directly with
/// no injection seam (matching this codebase's existing convention — e.g.
/// AboutWindow's OpenUrl has no direct test either), so it's out of scope
/// for an automated unit test and is a manual/integration concern instead.
/// </summary>
public class ExternalLinkClickTests
{
    /// <summary>Records ShowConfirmAsync/ShowMessageAsync calls; ShowConfirmAsync's result is settable.</summary>
    private sealed class FakeUserDialogService : IUserDialogService
    {
        public int ConfirmCallCount { get; private set; }
        public string? LastConfirmMessage { get; private set; }
        public bool ConfirmResult { get; set; }

        public int MessageCallCount { get; private set; }
        public string? LastMessageTitle { get; private set; }
        public string? LastMessageBody { get; private set; }

        public Task ShowMessageAsync(string title, string message)
        {
            MessageCallCount++;
            LastMessageTitle = title;
            LastMessageBody = message;
            return Task.CompletedTask;
        }

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            ConfirmCallCount++;
            LastConfirmMessage = message;
            return Task.FromResult(ConfirmResult);
        }
    }

    private static (MainWindowViewModel vm, FakeUserDialogService dialog) CreateViewModel()
    {
        var loggerFactory = NullLoggerFactory.Instance;
        var dialog = new FakeUserDialogService();
        var documentService = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        var vm = MainWindowViewModelTestFactory.Create(
            NullLogger<MainWindowViewModel>.Instance,
            loggerFactory,
            documentService,
            new RedactionService(NullLogger<RedactionService>.Instance, loggerFactory),
            new PdfTextExtractionService(NullLogger<PdfTextExtractionService>.Instance),
            new PdfSearchService(NullLogger<PdfSearchService>.Instance),
            new SignatureVerificationService(null),
            new FilenameSuggestionService(),
            new ToastService(),
            dialogService: dialog);
        return (vm, dialog);
    }

    [Theory]
    [InlineData("https://example.com/path?query=1")]
    [InlineData("http://example.com")]
    [InlineData("mailto:someone@example.com")]
    public async Task OpenExternalLinkCommand_AllowlistedScheme_AsksForConfirmationWithTheUrlVisible(string uri)
    {
        var (vm, dialog) = CreateViewModel();
        dialog.ConfirmResult = false; // decline — never reaches the real browser-open call

        await vm.Links.OpenExternalLinkCommand.Execute(uri).FirstAsync();

        dialog.ConfirmCallCount.Should().Be(1,
            "an allowlisted scheme must always confirm before navigating — PDFs are a phishing vector");
        dialog.LastConfirmMessage.Should().Contain(uri,
            "the confirmation must show the actual target URL, not just \"open this link?\"");
    }

    // #2710: the site is named, and an address that can pass for another site's says so.
    [Theory]
    [InlineData("https://example.com/path", "Site: example.com\n", false, false)]
    [InlineData("https://\u0430pple.com/id", "Site: xn--pple-43d.com\n", true, false)]
    [InlineData("https://xn--pple-43d.com/id", "Site: xn--pple-43d.com\n", true, false)]
    [InlineData("https://www.mybank.com@evil.example/x", "Site: evil.example\n", false, true)]
    [InlineData("mailto:help@\u0430pple.com", "Email goes to: xn--pple-43d.com\n", true, false)]
    [InlineData("mailto:someone@example.com", "To: someone@example.com\n", false, false)]
    [InlineData("mailto:someone@example.com,help@\u0430pple.com", "Email goes to: xn--pple-43d.com\n", true, false)]
    [InlineData("mailto:someone@example.com?bcc=help@\u0430pple.com", "Email goes to: xn--pple-43d.com\n", true, false)]
    public async Task OpenExternalLinkCommand_NamesTheSite_AndSaysWhenTheAddressCanMislead(
        string uri, string? site, bool otherLetters, bool userName)
    {
        var (vm, dialog) = CreateViewModel();

        await vm.Links.OpenExternalLinkCommand.Execute(uri).FirstAsync();

        if (site == null)
            dialog.LastConfirmMessage.Should().NotContain("Site:").And.NotContain("Email goes to:");
        else
            dialog.LastConfirmMessage.Should().Contain(site);
        dialog.LastConfirmMessage!.Contains("outside the basic Latin alphabet", StringComparison.Ordinal).Should().Be(otherLetters);
        dialog.LastConfirmMessage.Contains("before the @", StringComparison.Ordinal).Should().Be(userName);
    }

    [Theory]
    [InlineData("https://example.com/path", "https://example.com/path")]
    [InlineData("https://\u0430pple.com/id", "https://\u0430pple.com/id (site: xn--pple-43d.com)")]
    [InlineData("https://www.mybank.com@evil.example/x", "https://www.mybank.com@evil.example/x (site: evil.example)")]
    [InlineData("mailto:someone@example.com", "mailto:someone@example.com")]
    [InlineData("Go to page 3", "Go to page 3")]
    public void HoveredLink_NamesTheSite_OnlyWhenTheAddressCanMislead(string target, string shown)
    {
        var (vm, _) = CreateViewModel();

        vm.Links.SetHoveredLinkTarget(target);

        vm.Links.HoveredLinkTarget.Should().Be(shown);
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.com/file")]
    [InlineData("not a url at all")]
    public async Task OpenExternalLinkCommand_DisallowedScheme_NeverConfirms_BlocksWithMessage(string uri)
    {
        var (vm, dialog) = CreateViewModel();
        dialog.ConfirmResult = true; // even if it *would* confirm, this path must never reach that dialog

        await vm.Links.OpenExternalLinkCommand.Execute(uri).FirstAsync();

        dialog.ConfirmCallCount.Should().Be(0,
            "a disallowed/malformed scheme must be blocked before ever asking to confirm — " +
            "defense in depth in case the PdfLinkParser-level filter is ever bypassed or changed");
        dialog.MessageCallCount.Should().Be(1);
        dialog.LastMessageTitle.Should().Be("Link Blocked");
    }

    [Fact]
    public async Task OpenExternalLinkCommand_UserDeclines_DoesNotThrow()
    {
        var (vm, dialog) = CreateViewModel();
        dialog.ConfirmResult = false;

        // Must complete cleanly without attempting to open anything —
        // the real assertion is "no exception, and UrlOpener.Open is
        // unreachable from this branch by construction" (see the code:
        // it returns immediately after an unconfirmed ShowConfirmAsync).
        var act = async () =>         await vm.Links.OpenExternalLinkCommand.Execute("https://example.com").FirstAsync();
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task OpenExternalLinkCommand_Mailto_DropsAttach_AndListsWhoItGoesTo()
    {
        var (vm, dialog) = CreateViewModel();
        dialog.ConfirmResult = false;

        await vm.Links.OpenExternalLinkCommand.Execute(
            "mailto:someone@example.com?cc=copy@example.com&attach=/tmp/secret").FirstAsync();

        dialog.LastConfirmMessage.Should().Contain("mailto:someone@example.com?cc=copy@example.com");
        dialog.LastConfirmMessage.Should().NotContain("attach");
        dialog.LastConfirmMessage.Should().Contain("To: someone@example.com");
        dialog.LastConfirmMessage.Should().Contain("Cc: copy@example.com");
    }

    // Every field of a kind reaches the mail program, so the question names them all.
    [Theory]
    [InlineData("mailto:a@example.com?cc=b@example.com&cc=c@example.com&CC=d@example.com",
        "To: a@example.com\nCc: b@example.com, c@example.com, d@example.com\n\n")]
    [InlineData("mailto:?to=a@example.com&bcc=b@example.com&to=c@example.com&bcc=d@example.com",
        "To: a@example.com, c@example.com\nBcc: b@example.com, d@example.com\n\n")]
    [InlineData("mailto:a@example.com?bcc=b@example.com&bcc=", "To: a@example.com\nBcc: b@example.com\n\n")]
    [InlineData("mailto:?to=a@example.com,b@example.com&%62cc=c%40example.com",
        "To: a@example.com,b@example.com\nBcc: c@example.com\n\n")]
    [InlineData("mailto:a@example.com,b+c@example.com;d@example.com?cc=e@example.com",
        "To: a@example.com, b+c@example.com,d@example.com\nCc: e@example.com\n\n")]
    // RFC 6068: "+" is itself, not a space.
    [InlineData("mailto:name+tag@example.com?cc=other%2Btag@example.com",
        "To: name+tag@example.com\nCc: other+tag@example.com\n\n")]
    // A line break or a hidden character can't write a line of its own or turn the text around.
    [InlineData("mailto:a@example.com?bcc=b@example.com%0D%0ACc:%20boss@example.com",
        "To: a@example.com\nBcc: b@example.com[U+000D][U+000A]Cc: boss@example.com\n\n")]
    [InlineData("mailto:a@example.com?cc=b@example.com%E2%80%A8Bcc:%09c%E2%80%AE",
        "To: a@example.com\nCc: b@example.com[U+2028]Bcc:[U+0009]c[U+202E]\n\n")]
    [InlineData("mailto:?subject=Hello", "")]
    [InlineData("https://example.com/?cc=a@example.com", "")]
    public void RecipientsForDisplay_ListsEveryoneTheEmailGoesTo(string link, string shown) =>
        MailtoLink.RecipientsForDisplay(UrlOpener.ToOpenableTarget(link)!).Should().Be(shown);

    [Theory]
    [InlineData("Launch", "launches an external application or file")]
    [InlineData("GoToE", "navigates into an embedded file")]
    [InlineData("GoToR", "navigates into a remote file")]
    [InlineData("URI:file", "'file'")]
    public async Task ShowDangerousLinkRefusalCommand_ExplainsWhyEachActionTypeWasBlocked(
        string actionType, string expectedReasonFragment)
    {
        var (vm, dialog) = CreateViewModel();

        await vm.Links.ShowDangerousLinkRefusalCommand.Execute(actionType).FirstAsync();

        dialog.MessageCallCount.Should().Be(1);
        dialog.LastMessageTitle.Should().Be("Link Blocked");
        dialog.LastMessageBody.Should().Contain(expectedReasonFragment,
            "the refusal message should explain *why* this specific action type was blocked, " +
            "not just that something was blocked");
    }
}
