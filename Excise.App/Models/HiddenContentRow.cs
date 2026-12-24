using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.HiddenContent;
using Excise.Core.Primitives;
using ReactiveUI;

namespace Excise.App.Models;

/// <summary>A row of the Hidden Content pane (#2687): a kind of finding, or one finding under it.</summary>
internal abstract class HiddenContentRow : ReactiveObject
{
    /// <summary>What a screen reader says for the row.</summary>
    public abstract string AutomationName { get; }
}

/// <summary>
/// One kind of hidden content, with how many there are and a checkbox for Save Cleaned Copy (#2688). The first
/// kind of a group carries the group's heading.
/// </summary>
internal sealed class HiddenContentKindRow : HiddenContentRow
{
    private readonly Action<HiddenContentKindRow> _tickChanged;
    private bool _isTicked;

    public HiddenContentKindRow(
        HiddenContentChoice? choice, string? groupTitle, int count, bool isTicked, Action<HiddenContentKindRow> tickChanged)
    {
        Choice = choice;
        GroupTitle = groupTitle;
        Count = count;
        _isTicked = isTicked && choice != null;
        _tickChanged = tickChanged;
    }

    /// <summary>What ticking it removes from the cleaned copy. Null for covered text, which is marked for redaction instead.</summary>
    public HiddenContentChoice? Choice { get; }

    public bool IsRemovable => Choice != null;

    /// <summary>The heading above this row; null when the row above belongs to the same group.</summary>
    public string? GroupTitle { get; }

    public bool HasGroupTitle => GroupTitle != null;

    public int Count { get; }

    public string CountText => Count.ToString(CultureInfo.CurrentCulture);

    public string Title => HiddenContentWords.Title(Choice);

    public string? ToolTipText => HiddenContentWords.Consequence(Choice);

    /// <summary>Remove it from the cleaned copy.</summary>
    public bool IsTicked
    {
        get => _isTicked;
        set
        {
            if (!IsRemovable || value == _isTicked)
                return;
            this.RaiseAndSetIfChanged(ref _isTicked, value);
            this.RaisePropertyChanged(nameof(AutomationName));
            _tickChanged(this);
        }
    }

    public override string AutomationName =>
        (GroupTitle == null ? "" : $"{GroupTitle}. ") + $"{Title}, {CountText}"
        + (IsRemovable ? IsTicked ? ", ticked" : ", not ticked" : "");
}

/// <summary>
/// One finding. It copies what it shows, so the list does not hold the document that was checked in memory.
/// </summary>
internal sealed class HiddenContentFindingRow : HiddenContentRow
{
    public HiddenContentFindingRow(HiddenContentFinding finding)
    {
        Kind = finding.Kind;
        Explanation = Clean(finding.Explanation) ?? string.Empty;
        Name = Clean(finding.Name);
        Text = finding.IsValueWithheld ? "Password, not shown" : Clean(finding.Text);
        Places = [.. finding.Places.Select(p => new HiddenContentRowPlace(
            p.PageNumber, p.Area is { } area ? PdfPageRect.FromContentPoints(p.PageNumber, area) : null))];
    }

    public HiddenContentKind Kind { get; }

    public string? Name { get; }

    public string? Text { get; }

    /// <summary>Why it does not show.</summary>
    public string Explanation { get; }

    public IReadOnlyList<HiddenContentRowPlace> Places { get; }

    public bool HasName => Name != null;

    public bool HasText => Text != null;

    /// <summary>The pages it is on; empty when it belongs to none.</summary>
    public string PageText
    {
        get
        {
            var pages = Places.Select(p => p.PageNumber).Distinct().ToList();
            return pages switch
            {
                [] => string.Empty,
                [var only] => string.Create(CultureInfo.CurrentCulture, $"Page {only}"),
                _ => string.Create(CultureInfo.CurrentCulture, $"{pages.Count} pages"),
            };
        }
    }

    /// <summary>Text on the page that the user can mark for redaction. Not a scan's whole text: that would redact the scan.</summary>
    public bool CanMark => Kind is HiddenContentKind.CoveredText or HiddenContentKind.BackgroundColoredText
        or HiddenContentKind.InvisibleText or HiddenContentKind.ClippedText && Places.Any(p => p.Area != null);

    public string ToolTipText => string.Join(Environment.NewLine, new[] { Name, Text, Explanation }.Where(t => !string.IsNullOrEmpty(t)));

    public override string AutomationName => string.Join(", ", new[] { Name, Text, PageText, Explanation }.Where(t => !string.IsNullOrEmpty(t)));

    // The file chose these words, and this list is where someone looks for what it hides (#1205).
    private static string? Clean(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : UnicodeTextSafety.EscapeForDisplay(text.Trim());
}

/// <summary>A place of a finding; the area is null when there is nothing to outline.</summary>
internal readonly record struct HiddenContentRowPlace(int PageNumber, PdfPageRect? Area);

/// <summary>What the Hidden Content pane calls things.</summary>
internal static class HiddenContentWords
{
    public static string Title(HiddenContentGroup group) => group switch
    {
        HiddenContentGroup.Text => "Text you cannot see",
        HiddenContentGroup.FieldsAndComments => "Hidden fields and annotations",
        HiddenContentGroup.Layers => "Layers not shown",
        HiddenContentGroup.OutsidePage => "Outside the visible page",
        _ => "In the file, not on a page",
    };

    /// <summary>Null is covered text, the one kind without a checkbox.</summary>
    public static string Title(HiddenContentChoice? choice) => choice switch
    {
        null => "Covered text",
        HiddenContentChoice.BackgroundColoredText => "Text in the background color",
        HiddenContentChoice.InvisibleText => "Invisible text",
        HiddenContentChoice.ClippedText => "Cut-off text",
        HiddenContentChoice.ScanTextLayer => "Searchable text of scans",
        HiddenContentChoice.HiddenFields => "Hidden fields",
        HiddenContentChoice.PrintOnlyFields => "Fields shown only in print",
        HiddenContentChoice.HiddenComments => "Hidden annotations",
        HiddenContentChoice.PrintOnlyComments => "Annotations shown only in print",
        HiddenContentChoice.HiddenLayers => "Layers that are off",
        HiddenContentChoice.PrintOnlyLayers => "Layers shown only in print",
        HiddenContentChoice.ExtendedLayerContent => "Extended layer content",
        HiddenContentChoice.TextOutsidePage => "Text",
        HiddenContentChoice.PicturesOutsidePage => "Pictures",
        HiddenContentChoice.DrawingsOutsidePage => "Lines and shapes",
        HiddenContentChoice.PrinterMarks => "Printer's marks",
        HiddenContentChoice.Attachments => "Attachments",
        HiddenContentChoice.Scripts => "Scripts",
        _ => "Document details",
    };

    /// <summary>As <see cref="Title(HiddenContentChoice?)"/>, for a list without the group headings.</summary>
    public static string FullTitle(HiddenContentChoice? choice) => choice switch
    {
        HiddenContentChoice.TextOutsidePage => "Text outside the visible page",
        HiddenContentChoice.PicturesOutsidePage => "Pictures outside the visible page",
        HiddenContentChoice.DrawingsOutsidePage => "Lines and shapes outside the visible page",
        _ => Title(choice),
    };

    /// <summary>What removing it does that a reader may not expect; null for nothing.</summary>
    public static string? Consequence(HiddenContentChoice? choice) => choice switch
    {
        null => "Removing covered text can change how the page looks. Mark it for redaction instead.",
        HiddenContentChoice.ScanTextLayer => "Without it, the scanned pages can no longer be searched or copied from.",
        HiddenContentChoice.HiddenFields => "A form's calculations can stop working without its hidden fields.",
        HiddenContentChoice.PrintOnlyFields or HiddenContentChoice.PrintOnlyComments or HiddenContentChoice.PrintOnlyLayers =>
            "Without it, a printed copy looks different.",
        HiddenContentChoice.PrinterMarks => "A print shop may need these.",
        HiddenContentChoice.Scripts => "A form's calculations and checks can stop working without its scripts.",
        _ => null,
    };
}
