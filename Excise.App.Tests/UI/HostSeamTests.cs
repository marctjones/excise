using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using AwesomeAssertions;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Moq;
using Xunit;
using Excise.App.Models;
using Excise.App.ViewModels;

namespace Excise.App.Tests.UI;

/// <summary>
/// #1500 step 1: <see cref="IFilePicker"/>, <see cref="IWindowHost"/> and
/// <see cref="ITextClipboard"/>.
/// </summary>
/// <remarks>
/// <para>
/// These pin things that were NOT observable before the seams existed. A
/// command's picker request — its title, file-type filters, suggested filename
/// and start directory — was built inline as Avalonia
/// <c>FilePicker*Options</c> and handed straight to a sealed
/// <c>IStorageProvider</c>; the nine <c>*Override</c> test seams could only
/// intercept the PATH that came back, never the ask. Likewise
/// <c>ExitCommand</c>'s shutdown request went to
/// <c>Application.Current.ApplicationLifetime</c>, which is null in a headless
/// host and settable only once, so "did Exit try to quit?" had no answer.
/// </para>
/// <para>
/// The requests asserted here are the pre-#1500 strings verbatim. That is the
/// point: this is a structural step, so these tests are the record of what the
/// inline options said.
/// </para>
/// </remarks>
[Collection("AvaloniaTests")]
public class HostSeamTests
{
    /// <summary>Word finds the copied part by the header's byte offsets, not by the comments (#2621).</summary>
    [Fact]
    public void WindowsHtml_SaysInBytesWhereTheCopiedPartIs()
    {
        var bytes = CopiedText.WindowsHtml("<html>é<body><!--StartFragment--><b>Añejo “x”</b><!--EndFragment--></body></html>");
        var header = System.Text.Encoding.UTF8.GetString(bytes);
        int At(string name) => int.Parse(header[(header.IndexOf(name + ":", StringComparison.Ordinal) + name.Length + 1)..][..10],
            System.Globalization.CultureInfo.InvariantCulture);

        System.Text.Encoding.UTF8.GetString(bytes[At("StartFragment")..At("EndFragment")]).Should().Be("<b>Añejo “x”</b>");
        System.Text.Encoding.UTF8.GetString(bytes[At("StartHTML")..At("EndHTML")]).Should().StartWith("<html>").And.EndWith("</html>");
    }

    [Fact]
    public void WindowHost_IsTheHostTheViewModelWasGiven()
    {
        var host = new FakeWindowHost();
        var vm = MainWindowViewModelTestFactory.Create(windowHost: host);

        vm.WindowHost.Should().BeSameAs(host,
            "tests steer the owner window through the host the view model's pickers and dialogs use");
    }

    [FixedAvaloniaFact]
    public async Task ExitCommand_WithNothingUnsaved_AsksTheHostToShutDown()
    {
        // Previously unobservable: the real path read a desktop
        // ApplicationLifetime that a headless test cannot create.
        var host = new FakeWindowHost();
        var vm = MainWindowViewModelTestFactory.Create(windowHost: host);

        await vm.ExitCommand.Execute();

        host.ShutdownRequests.Should().Be(1);
    }

    [FixedAvaloniaFact]
    public async Task OpenFileCommand_AsksForASinglePdf()
    {
        var picker = new RecordingFilePicker();   // defaults to "user cancelled"
        var vm = MainWindowViewModelTestFactory.Create(filePicker: picker);

        await vm.OpenFileCommand.Execute();

        var request = picker.LastOpenRequest;
        request.Should().NotBeNull();
        request!.Title.Should().Be("Open");
        request.AllowMultiple.Should().BeFalse();
        request.Filters.Should().ContainSingle()
            .Which.Patterns.Should().StartWith("*.pdf").And.Contain("*.tif", "images open too (#2380)");

        vm.IsDocumentLoaded.Should().BeFalse("the picker was cancelled");
    }

    [FixedAvaloniaFact]
    public async Task OpenFileCommand_OpensNothing_WhenNoStorageProviderIsAvailable()
    {
        // The production adapter with a host that has neither a window nor an
        // override: the command must fall through quietly, exactly as the
        // pre-#1500 "storage provider unavailable" early return did.
        var vm = MainWindowViewModelTestFactory.Create(windowHost: new FakeWindowHost());

        await vm.OpenFileCommand.Execute();

        vm.IsDocumentLoaded.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task CopyTextCommand_WithNoDocument_DoesNotTouchTheClipboard()
    {
        var clipboard = new FakeTextClipboard();
        var vm = MainWindowViewModelTestFactory.Create(clipboard: clipboard);

        await vm.ClipboardEdit.CopyTextCommand.Execute();

        clipboard.SetCount.Should().Be(0);
    }

    [FixedAvaloniaFact]
    public async Task SetSelectedTextAndCopy_IsNotListed_WhenTheOsClipboardIsUnavailable()
    {
        // #2540: an unavailable clipboard means nothing was copied, so the copy history
        // must not say it was; the selection itself stays.
        var clipboard = new FakeTextClipboard { IsAvailable = false };
        var vm = MainWindowViewModelTestFactory.Create(clipboard: clipboard);

        await vm.SetSelectedTextAndCopyAsync("hello");

        clipboard.SetCount.Should().Be(1, "the copy was attempted");
        clipboard.Text.Should().BeNull("...and reported unavailable");
        vm.CopyHistory.Entries.Should().BeEmpty();
        vm.TextSelection.Text.Should().Be("hello");
    }

    [FixedAvaloniaFact]
    public async Task SetSelectedTextAndCopy_PutsTheTextOnAnAvailableClipboard()
    {
        var clipboard = new FakeTextClipboard();
        var vm = MainWindowViewModelTestFactory.Create(clipboard: clipboard);

        await vm.SetSelectedTextAndCopyAsync("hello");

        clipboard.Text.Should().Be("hello");
    }

    /// <summary>
    /// The redacted-copy save request. Its title, its MIME-typed "PDF Document"
    /// filter (which differs from every other PDF picker in the app) and its
    /// start-beside-the-source behaviour were previously buried in a private
    /// method that needed a real <c>Window</c> to call.
    /// </summary>
    [Fact]
    public void Shortcuts_UseGlyphsOnMac_TabShortcutsStayControl()
    {
        var keys = Keys(true);

        keys["Save"].Should().Be("⌘S");
        keys["Save As"].Should().Be("⇧⌘S");
        keys["Find Previous"].Should().Be("⇧⌘G");
        keys["Zoom In"].Should().Be("⌘+");
        keys["Next / Previous Document Tab"].Should().Be("⌃Tab / ⌃⇧Tab");
        keys.Values.Should().NotContain(k => k.Contains("Ctrl") || k.Contains("Shift+"));
    }

    [Fact]
    public void Shortcuts_UseWordsOnWindowsAndLinux()
    {
        var keys = Keys(false);

        keys["Save"].Should().Be("Ctrl+S");
        keys["Save As"].Should().Be("Ctrl+Shift+S");
        keys["Find Previous"].Should().Be("Shift+F3");
        keys["Zoom In"].Should().Be("Ctrl++");
        keys["Next / Previous Document Tab"].Should().Be("Ctrl+Tab / Ctrl+Shift+Tab");
        keys.Values.Should().NotContain(k => k.Contains('⌘') || k.Contains('⇧') || k.Contains('⌃') || k.Contains('⌥'));
    }

    /// <summary>#2319: every reading shortcut the window binds is listed.</summary>
    [Fact]
    public void Shortcuts_ListTheReadingShortcuts()
    {
        var keys = Keys(false);

        keys["Fit Width"].Should().Be("Ctrl+2");
        keys["Fit Page"].Should().Be("Ctrl+0");
        keys["Actual Size"].Should().Be("Ctrl+1");
        keys["Use Selection for Find"].Should().Be("Ctrl+E");
        keys["Excise Help"].Should().Be("F1");
        keys["Keyboard Shortcuts"].Should().Be("Ctrl+/");
        keys["Continuous Scroll"].Should().Be("Ctrl+Shift+C");
        keys["Outline sidebar"].Should().Be("Ctrl+Shift+O");
        keys["Thumbnails sidebar"].Should().Be("Ctrl+Shift+T");
        keys["First / Last Page"].Should().Be("Home / End");
        keys["Next Page"].Should().Be("PgDn, Space, Down");
        keys["Previous Page"].Should().Be("PgUp, Shift+Space, Up");
        keys["Go to Page"].Should().Be("Ctrl+G");
        keys["Go Back"].Should().Be("Alt+Left");
    }

    /// <summary>#2495: the keys column holds keys only; where a key works belongs in the action.</summary>
    [Fact]
    public void Shortcuts_KeysColumnHoldsOnlyKeys()
    {
        foreach (var mac in new[] { true, false })
        {
            var rows = Excise.App.ViewModels.HelpActions.KeyboardShortcuts(mac).Groups.SelectMany(g => g.Rows).ToList();
            rows.Should().OnlyContain(r => !r.Keys.Contains('(') && !r.Keys.Contains(" - "),
                "a key column entry like \"Delete (in Thumbnails)\" mixes prose into the keys");
        }
    }

    /// <summary>The first row for each action; the tab keys appear twice, and the first is the one checked.</summary>
    private static Dictionary<string, string> Keys(bool mac)
    {
        var keys = new Dictionary<string, string>();
        foreach (var row in Excise.App.ViewModels.HelpActions.KeyboardShortcuts(mac).Groups.SelectMany(g => g.Rows))
            keys.TryAdd(row.Action, row.Keys);
        return keys;
    }

    [Theory]
    [InlineData("Primary+O", true, "⌘O")]
    [InlineData("Primary+O", false, "Ctrl+O")]
    [InlineData("Primary+Shift+S", true, "⇧⌘S")]
    // #2524: Apple order (⌃⌥⇧⌘) whatever order the chord names the modifiers in.
    [InlineData("Shift+Primary+O", true, "⇧⌘O")]
    [InlineData("Primary+Ctrl+Alt+Shift+K", true, "⌃⌥⇧⌘K")]
    [InlineData("Primary+Shift+S", false, "Ctrl+Shift+S")]
    [InlineData("Ctrl+Tab", true, "⌃Tab")]
    [InlineData("Ctrl+Tab", false, "Ctrl+Tab")]
    [InlineData("Primary+Alt+I", true, "⌥⌘I")]
    [InlineData("Primary+Alt+I", false, "Ctrl+Alt+I")]
    [InlineData("Primary++", true, "⌘+")]
    [InlineData("Primary++", false, "Ctrl++")]
    [InlineData("Primary+-", true, "⌘-")]
    [InlineData("F3", true, "F3")]
    [InlineData("F3", false, "F3")]
    public void ShortcutNotation_FormatsPerPlatform(string chord, bool mac, string expected)
    {
        Excise.App.Services.ShortcutNotation.Format(chord, mac).Should().Be(expected);
    }

    [Fact]
    public void SearchMatch_ShowsAOneBasedPageNumber()
    {
        new Excise.App.Models.SearchMatch { PageIndex = 0 }.PageNumber.Should().Be(1);
    }

    [Fact]
    public void RedactedSaveRequest_StatesThePendingCountAndOpensBesideTheSource()
    {
        var picker = new RecordingFilePicker();
        var vm = MainWindowViewModelTestFactory.Create(filePicker: picker);

        var suggested = Path.Combine(Path.GetTempPath(), "case-notes.pdf");
        var request = vm.Redaction.BuildRedactedSaveRequest(suggested);

        request.Title.Should().Be("Save Redacted PDF (0 areas will be redacted)");
        request.DefaultExtension.Should().Be("pdf");
        request.SuggestedFileName.Should().Be("case-notes.pdf");
        request.SuggestedStartDirectory.Should().Be(Path.GetDirectoryName(suggested));

        var filter = request.Filters.Should().ContainSingle().Subject;
        filter.Name.Should().Be("PDF Document");
        filter.Patterns.Should().Equal("*.pdf");
        filter.MimeTypes.Should().NotBeNull();
        filter.MimeTypes!.Should().Equal("application/pdf");
    }

    [Fact]
    public void PdfFilter_IsOneDefinitionSharedByEveryPdfPicker()
    {
        // Two call sites offering different patterns for "a PDF" is the drift
        // the shared filters exist to prevent.
        FilePickerFilters.Pdf.Name.Should().Be("PDF Files");
        FilePickerFilters.Pdf.Patterns.Should().Equal("*.pdf");
        FilePickerFilters.Pdf.MimeTypes.Should().BeNull();

        FilePickerFilters.Pkcs12Certificate.Patterns.Should().Equal("*.p12", "*.pfx");
        FilePickerFilters.Images.Patterns.Should()
            .Equal("*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp");
        FilePickerFilters.Png.Patterns.Should().Equal("*.png");
        FilePickerFilters.Jpeg.Patterns.Should().Equal("*.jpg", "*.jpeg");
    }

    // The two source scans that lived here (#1500: no Application.Current read and
    // no direct window.json/zoom.txt/recent.txt access in a view model) moved to
    // scripts/check-viewmodel-seams.sh, a t0 gate (#1773): they read source text
    // and need nothing from this host.
}
