using Avalonia.Input;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// The macOS native menu's titles and key equivalents, pinned as the user sees
/// them (#1836 rule 2). The gestures are derived from <c>PdfCommandRegistry</c>,
/// not typed beside it, so this table is what proves that derivation
/// changes nothing. Each row is <c>menu path|Key+Modifiers</c>; a row with no
/// key equivalent ends in <c>|</c>.
/// </summary>
[Collection("AvaloniaTests")]
public class MacNativeMenuTitlesAndGesturesTests
{
    private static readonly string[] Expected =
    [
        "File|",
        "File/Open...|O+Meta",
        "File/Open Recent|",
        "File/Open in New Tab...|T+Meta",
        "File/Save|S+Meta",
        "File/Save As...|S+Shift, Meta",
        "File/Save Flattened Copy...|",
        // #2473: generated from the one menu definition, so signing is no longer missing on macOS.
        "File/Sign with Certificate...|",
        "File/Export|",
        "File/Export/Current Page as Image...|",
        "File/Export/All Pages as Images...|",
        "File/Export/Comments...|",
        "File/Export/Form Data...|",
        "File/Import Comments or Form Data...|",
        "File/Document Properties...|",
        // #2410: Print moved from Document to File, keeping its key equivalent.
        "File/Print...|P+Meta",
        "File/Print to PDF...|",
        "File/Close Document|W+Meta",
        "Edit|",
        "Edit/Undo|Z+Meta",
        "Edit/Redo|Z+Shift, Meta",
        "Edit/Cut|X+Meta",
        // Into the focused text box or form field.
        "Edit/Paste|V+Meta",
        // #2456: the standard titles, and Edit > Find with Use Selection for Find on ⌘E.
        "Edit/Copy|C+Meta",
        "Edit/Copy Page as Image|",
        "Edit/Copy Area as Image|",
        "Edit/Select All|A+Meta",
        "Edit/Find|",
        "Edit/Find/Find...|F+Meta",
        // Approved shortcut changes (#1976, #1977); retain every other frozen row.
        "Edit/Find/Find Next|G+Meta",
        "Edit/Find/Find Previous|G+Shift, Meta",
        "Edit/Find/Use Selection for Find|E+Meta",
        "Edit/Select Text Mode|",
        "Edit/Add Text|",
        "Edit/Form Authoring Mode|",
        "Edit/Go to Next Pending Type-over Edit|",
        "Edit/Discard Pending Type-over Edits|",
        // #2456: View follows Edit.
        "View|",
        "View/Zoom In|OemPlus+Meta",
        "View/Zoom Out|OemMinus+Meta",
        // #2458: Preview's ⌘0 Actual Size and ⌘9 Zoom to Fit.
        "View/Actual Size|D0+Meta",
        "View/Fit Width|D1+Meta",
        "View/Fit Page|D9+Meta",
        "View/Page Layout|",
        "View/Page Layout/Continuous Scroll|C+Shift, Meta",
        "View/Page Layout/Two Pages|",
        "View/Page Layout/Show Cover Page Alone|",
        "View/Rotate View (Not Saved)|",
        "View/Rotate View (Not Saved)/Left 90°|L+Shift, Meta",
        "View/Rotate View (Not Saved)/Right 90°|R+Shift, Meta",
        "View/Rotate View (Not Saved)/As in the Document|",
        "View/Full Screen|F+Control, Meta",
        "View/Dark Pages|",
        "View/Navigation|",
        "View/Navigation/Go to Page...|G+Alt, Meta",
        // Key.OemOpenBrackets shares its value with Key.Oem4, so name it as the enum prints it.
        $"View/Navigation/Go Back|{Key.OemOpenBrackets}+Meta",
        $"View/Navigation/Go Forward|{Key.OemCloseBrackets}+Meta",
        "View/Navigation/Bookmark This Page|D+Meta",
        "View/Sidebar|",
        "View/Sidebar Panes|",
        "View/Sidebar Panes/Thumbnails|T+Shift, Meta",
        "View/Sidebar Panes/Outline|O+Shift, Meta",
        "View/Sidebar Panes/Bookmarks|",
        "View/Sidebar Panes/Comments|",
        "View/Sidebar Panes/Attachments|",
        "View/Sidebar Panes/Copy History|",
        "View/Sidebar Panes/Assistant|",
        "View/Toolbars|",
        "View/Toolbars/Annotation|",
        "View/Toolbars/Forms|",
        "View/Annotations and Form Fields|",
        "View/Annotations and Form Fields/Show Annotations|",
        "View/Annotations and Form Fields/Show Comments|",
        "View/Annotations and Form Fields/Show Form Fields and Links|",
        "View/Annotations and Form Fields/Highlight Form Fields|",
        // #2410: the everyday tools, then Stamp, then the rarer spec tools.
        "Annotate|",
        "Annotate/Highlight|",
        "Annotate/Underline|",
        "Annotate/Strikethrough|",
        "Annotate/Sticky Note|",
        "Annotate/Text Box|",
        "Annotate/Draw (Ink)|",
        "Annotate/Square|",
        "Annotate/Circle|",
        "Annotate/Line|",
        "Annotate/Arrow|",
        "Annotate/Image Stamp...|",
        "Annotate/Place My Signature|",
        "Annotate/Place My Initials|",
        "Annotate/Signatures...|",
        "Annotate/Stamp|",
        "Annotate/Stamp/Check|",
        "Annotate/Stamp/Cross|",
        "Annotate/Stamp/Dot|",
        "Annotate/Stamp/Today's Date|",
        "Annotate/Stamp/Approved|",
        "Annotate/Stamp/Draft|",
        "Annotate/Stamp/Confidential|",
        "Annotate/Stamp/Final|",
        "Annotate/Stamp/More Stamps|",
        "Annotate/Stamp/More Stamps/Experimental|",
        "Annotate/Stamp/More Stamps/Not Approved|",
        "Annotate/Stamp/More Stamps/As Is|",
        "Annotate/Stamp/More Stamps/Expired|",
        "Annotate/Stamp/More Stamps/Not For Public Release|",
        "Annotate/Stamp/More Stamps/Sold|",
        "Annotate/Stamp/More Stamps/Departmental|",
        "Annotate/Stamp/More Stamps/Top Secret|",
        "Annotate/Stamp/More Stamps/For Comment|",
        "Annotate/Stamp/More Stamps/For Public Release|",
        "Annotate/Stamp/More Stamps/Information Only|",
        "Annotate/More Tools|",
        "Annotate/More Tools/Squiggly|",
        "Annotate/More Tools/Polygon|",
        "Annotate/More Tools/Polyline|",
        // #2411: one command each, acting on the selected pages or the current page.
        "Document|",
        "Document/Insert Pages...|",
        "Document/Insert Blank Page|",
        "Document/Insert Blank Page/Before This Page|",
        "Document/Insert Blank Page/After This Page|",
        "Document/Extract Page...|",
        "Document/Move Page Earlier|",
        "Document/Move Page Later|",
        "Document/Move Page To...|",
        "Document/Rotate Page Left 90°|L+Meta",
        "Document/Rotate Page Right 90°|R+Meta",
        "Document/Rotate Page 180°|",
        "Document/Crop Pages|",
        "Document/Remove Page|",
        "Document/Combine Files into PDF...|",
        "Document/Split Document...|",
        "Document/Security...|",
        "Document/Remove Restrictions...|",
        "Document/Enforce Document Restrictions|",
        "Document/Attachments|",
        "Document/Bates Numbering...|",
        "Document/Reduce File Size...|",
        "Redaction|",
        "Redaction/Redaction Mode|",
        "Redaction/Mark All for Redaction...|",
        "Redaction/Apply Redactions...|",
        "Tools|",
        "Tools/Check Certificate Signatures...|",
        "Tools/Certificates...|",
        "Tools/Auto-detect Form Fields|",
        "Tools/Invoice Data|",
        "Tools/Audit|",
        "Tools/Audit/Review Hidden Content|",
        "Tools/Audit/Review Redactions|",
        "Tools/Audit/Reveal Hidden Text|",
        "Tools/Audit/Reveal Hidden Annotations|",
        "Tools/Audit/Show Extended Layer Content|",
        "Window|",
        // The standard window commands (Apple HIG), then the tabs, then Bring All to Front.
        "Window/Minimize|M+Meta",
        "Window/Zoom|",
        "Window/Show Previous Tab|Tab+Control, Shift",
        "Window/Show Next Tab|Tab+Control",
        "Window/Move Tab to New Window|",
        "Window/Merge All Windows|",
        "Window/Bring All to Front|",
        "Help|",
        "Help/Excise Help|F1+None",
        "Help/Keyboard Shortcuts|OemQuestion+Meta"
    ];

    [FixedAvaloniaFact]
    public void EveryMenuItem_KeepsItsTitleAndKeyEquivalent()
    {
        var menu = MacNativeMenuTestHost.Create(MainWindowViewModelTestFactory.Create());

        // Open Recent lists the user's recent files and Window lists the process's open documents: data,
        // not structure, and other tests in the same process leave both behind (chunk 07 of t1 showed a
        // recent file where "No Recent Files" is expected, and extra document rows). The submenu titles
        // stay pinned; the rows under Open Recent are left out of both sides, and rows under Window are
        // compared only when the test expects them.
        var rows = Rows(menu, "").Where(r => !IsRecentFile(r) && (Expected.Contains(r) || !r.StartsWith("Window/", StringComparison.Ordinal)));

        rows.Should().Equal(Expected.Where(r => !IsRecentFile(r)));
    }

    [FixedAvaloniaFact]
    public void Cut_RemovesTheSelectionOfTheFocusedTextBox_AndIgnoresEverythingElse()
    {
        // TextBox.Cut needs a TopLevel for the clipboard.
        var box = new TextBox { Text = "abcdef", SelectionStart = 1, SelectionEnd = 3 };
        var readOnly = new TextBox { Text = "abcdef", SelectionStart = 1, SelectionEnd = 3, IsReadOnly = true };
        var window = new Window { Content = new StackPanel { Children = { box, readOnly } } };
        window.Show();

        MainWindow.CutFocusedText(box);
        box.Text.Should().Be("adef");

        MainWindow.CutFocusedText(readOnly);
        readOnly.Text.Should().Be("abcdef");

        MainWindow.CutFocusedText(new Button());
        MainWindow.CutFocusedText(null);
    }

    private static bool IsRecentFile(string row) => row.StartsWith("File/Open Recent/", StringComparison.Ordinal);

    private static IEnumerable<string> Rows(NativeMenu menu, string parent)
    {
        foreach (var item in menu.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator))
        {
            var path = parent + item.Header;
            var gesture = item.Gesture is { } g ? $"{g.Key}+{g.KeyModifiers}" : "";
            yield return $"{path}|{gesture}";
            if (item.Menu is { } submenu)
                foreach (var row in Rows(submenu, path + "/"))
                    yield return row;
        }
    }
}
