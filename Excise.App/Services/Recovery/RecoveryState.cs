using Excise.App.Models;
using Excise.Authoring.Editing;
using Excise.Content;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Objects.Primitives;
using Excise.Redaction.Matching;
using Excise.Redaction;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Excise.App.Services.Recovery;

/// <summary>
/// The part of a recovery copy that anyone who can open its folder can read, also for a document with a
/// password (#2664): which file it is of, and when it was kept. Nothing from the document is in it.
/// </summary>
internal sealed record RecoveryHeader
{
    /// <summary>The file the work was done on: the image, for an opened image.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>The file's size and date when it was opened. The changes fit no other version of it.</summary>
    public long Length { get; init; }
    public DateTime LastWriteTimeUtc { get; init; }

    public DateTime KeptAtUtc { get; init; }

    /// <summary>The copy holds the whole document, so the file at <see cref="Path"/> is not needed.</summary>
    public bool IsWholeDocument { get; init; }

    /// <summary>What the key is made with, for a document with a password; empty otherwise.</summary>
    public byte[] Salt { get; init; } = [];

    /// <summary>The part of every chunk's nonce that belongs to this copy alone.</summary>
    public byte[] NoncePrefix { get; init; } = [];

    internal bool IsEncrypted => Salt.Length > 0;
}

/// <summary>The unsaved work that is not in the document's own objects (#2664).</summary>
internal sealed record RecoveryState
{
    public UnsavedEditCounts Edits { get; init; } = new();
    public bool MayReplaceOriginal { get; init; }
    public int PageIndex { get; init; }
    public List<RecoveredTextBox> TextBoxes { get; init; } = [];
    public List<RecoveredMark> Marks { get; init; } = [];

    /// <summary>A note's card open on the page with text or a size not yet in the document.</summary>
    public RecoveredNote? Note { get; init; }

    /// <summary>A text box annotation being typed.</summary>
    public RecoveredFreeText? FreeText { get; init; }

    /// <summary>Text typed in form fields and not yet stored in them.</summary>
    public List<RecoveredFieldText> FieldTexts { get; init; } = [];
}

/// <summary>How many edits of each kind were unsaved. Pending marks and text boxes are counted from themselves.</summary>
internal sealed record UnsavedEditCounts
{
    public int RemovedPages { get; init; }
    public int PageEdits { get; init; }
    public int FormFieldEdits { get; init; }
    public int AnnotationEdits { get; init; }
    public int AppliedRedactions { get; init; }
    public int FlattenedTypewriterEdits { get; init; }
    public int UndoneSavedEdits { get; init; }
    public int UndoneSavedAnswers { get; init; }
}

internal sealed record RecoveredBox(double Left, double Bottom, double Right, double Top)
{
    internal static RecoveredBox From(PdfRectangle r) => new(r.Left, r.Bottom, r.Right, r.Top);
    internal PdfRectangle ToRectangle() => new(Left, Bottom, Right, Top);
}

internal sealed record RecoveredNote(int PageNumber, RecoveredBox Rect, RecoveredBox Card, string Text, bool IsNew, bool IsResized, bool IsReadOnly);

internal sealed record RecoveredFreeText(int PageNumber, RecoveredBox Rect, string Text);

/// <param name="ObjectNumber">The field's object, which tells apart fields without a name of their own.</param>
internal sealed record RecoveredFieldText(string FieldName, int? ObjectNumber, string Text);

internal sealed record RecoveredTextBox(
    int PageNumber, RecoveredBox Bounds, string Text, string FontName, double FontSize,
    double Red, double Green, double Blue, TextAlignment Alignment, double LineSpacing)
{
    internal static RecoveredTextBox From(PdfTypewriterTextOperation box) => new(
        box.PageNumber, RecoveredBox.From(box.Bounds), box.Text, box.Style.FontName, box.Style.FontSize,
        box.Style.Color.R, box.Style.Color.G, box.Style.Color.B, box.Style.Alignment, box.Style.LineSpacing);

    internal PdfTypewriterTextOperation ToOperation() => PdfTypewriterTextOperation.Create(
        PageNumber, Bounds.ToRectangle(), Text,
        new PdfTypewriterTextStyle(FontName, FontSize, new PdfColor(Red, Green, Blue), Alignment, LineSpacing));
}

/// <summary>An area or a search match marked for redaction and not applied yet.</summary>
internal sealed record RecoveredMark
{
    public int PageNumber { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public PdfCoordinateSpace Space { get; init; }
    public double UnitsPerPoint { get; init; }
    public string PreviewText { get; init; } = string.Empty;
    public bool FromTextSelection { get; init; }
    public DateTime MarkedTime { get; init; }
    public SearchTerm? Term { get; init; }
    public List<RecoveredBox> MatchBoxes { get; init; } = [];
    public TextMatchPlace MatchPlace { get; init; }
    public string MatchContext { get; init; } = string.Empty;

    internal static RecoveredMark From(PendingRedaction mark) => new()
    {
        PageNumber = mark.PageNumber,
        X = mark.PageArea.X,
        Y = mark.PageArea.Y,
        Width = mark.PageArea.Width,
        Height = mark.PageArea.Height,
        Space = mark.PageArea.Space,
        UnitsPerPoint = mark.PageArea.UnitsPerPoint,
        PreviewText = mark.PreviewText,
        FromTextSelection = mark.FromTextSelection,
        MarkedTime = mark.MarkedTime,
        Term = mark.Match?.Term,
        MatchBoxes = mark.Match?.Boxes.Select(RecoveredBox.From).ToList() ?? [],
        MatchPlace = mark.Match?.Place ?? default,
        MatchContext = mark.Match?.Context ?? string.Empty,
    };

    internal PendingRedaction ToMark() => new()
    {
        PageNumber = PageNumber,
        PageArea = new PdfPageRect(PageNumber, X, Y, Width, Height, Space, UnitsPerPoint),
        PreviewText = PreviewText,
        FromTextSelection = FromTextSelection,
        MarkedTime = MarkedTime,
        Match = Term == null
            ? null
            : new SearchMark(Term, MatchBoxes.Select(b => b.ToRectangle()).ToList(), MatchPlace, MatchContext),
    };
}

/// <summary>What was read back from a recovery copy.</summary>
/// <param name="WholeDocumentPath">The document itself, in a file of the app's own; null when the original has it.</param>
/// <param name="Password">The password the document opens with.</param>
internal sealed record RecoveredWork(
    RecoveryHeader Header, RecoveryState State, DocumentChanges Changes, string? WholeDocumentPath, string? Password)
{
    internal string PathToOpen => WholeDocumentPath ?? Header.Path;

    /// <summary>The copy it was read from.</summary>
    internal string CopyPath { get; init; } = string.Empty;
}
