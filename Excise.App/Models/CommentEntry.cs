using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.App.Models;

/// <summary>
/// One row of the Comments pane (#2372): a comment, or a reply shown under the comment it answers.
/// It copies what it shows and keeps only a <see cref="PdfAnnotationLocator"/>, so the list does not
/// hold a closed document in memory.
/// </summary>
internal sealed class CommentEntry
{
    private CommentEntry(PdfComment comment, bool isReply)
    {
        var annotation = comment.Annotation;
        Locator = comment.Locator;
        IsReply = isReply;
        Kind = isReply ? Strings.Reply : KindOf(annotation);
        // The author is an identity claim made by the file: show hidden bidi controls (#1205).
        Author = UnicodeTextSafety.EscapeForDisplay((annotation.Author ?? string.Empty).Trim());
        Text = TextOf(annotation);
        Date = annotation.ModDate ?? annotation.CreationDate;
        State = comment.State;
        // Before the icon's fixed size: a note's /Rect may be empty (§12.5.6.4).
        Area = PdfPageRect.FromContentPoints(Locator.PageNumber, annotation.DisplayBox(0, null));
        Color = annotation.Color is { } c ? new ArgbColor(255, Channel(c.R), Channel(c.G), Channel(c.B)) : null;
    }

    public PdfAnnotationLocator Locator { get; }

    /// <summary>1-based.</summary>
    public int PageNumber => Locator.PageNumber;

    public bool IsReply { get; }

    /// <summary>What kind of annotation it is, in the words of the annotation menu.</summary>
    public string Kind { get; }

    /// <summary>Who wrote it; empty when the file does not say.</summary>
    public string Author { get; }

    /// <summary>The comment's text; empty for a mark without any.</summary>
    public string Text { get; }

    public DateTimeOffset? Date { get; }

    public PdfReviewState State { get; }

    /// <summary>Where it is, for the viewer to scroll to and mark.</summary>
    public PdfPageRect Area { get; }

    /// <summary>The annotation's colour; null when it names none.</summary>
    public ArgbColor? Color { get; }

    public bool HasColor => Color != null && !IsReply;

    public bool HasText => Text.Length > 0;

    /// <summary>The row's first line: the author, or the kind when there is none.</summary>
    public string Heading => Author.Length > 0 ? Author : Kind;

    /// <summary>Beside the heading; a reply is on its comment's page.</summary>
    public string PageText => IsReply ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"p. {PageNumber}");

    /// <summary>The row's second line: kind, date and review state, whichever there are.</summary>
    public string DetailText
    {
        get
        {
            var parts = new List<string>(3);
            if (State != PdfReviewState.None)
                parts.Add(State.ToString());
            if (Author.Length > 0)
                parts.Add(Kind);
            if (Date is { } date)
                parts.Add(date.ToLocalTime().ToString("d", CultureInfo.CurrentCulture));
            return string.Join(" · ", parts);
        }
    }

    public bool HasDetail => DetailText.Length > 0;

    public double Indent => IsReply ? 14 : 0;

    /// <summary>What a screen reader announces for the row.</summary>
    public string AutomationName
    {
        get
        {
            var parts = new List<string>(4) { Author.Length > 0 ? UiText.Format(Strings.By, Kind, Author) : Kind };
            if (!IsReply)
                parts.Add(UiText.Format(Strings.Page3, PageNumber));
            if (State != PdfReviewState.None)
                parts.Add(State.ToString());
            if (HasText)
                parts.Add(Text);
            return string.Join(", ", parts);
        }
    }

    /// <summary>The whole comment, for a row that cuts it short.</summary>
    public string ToolTipText
    {
        get
        {
            var when = Date is { } date ? date.ToLocalTime().ToString("f", CultureInfo.CurrentCulture) : null;
            return string.Join(Environment.NewLine, new[] { Heading, when, HasText ? Text : null }.Where(s => s != null));
        }
    }

    /// <summary>Whether every word of a filter is in the comment's author, text, kind, state or page.</summary>
    internal bool Matches(IReadOnlyList<string> words)
    {
        var haystack = string.Join('\n', Author, Text, Kind, State, UiText.Format(Strings.Page3, PageNumber));
        return words.All(w => haystack.Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>A comment's rows: itself, then its replies, and theirs, one step in.</summary>
    internal static IReadOnlyList<CommentEntry> RowsOf(PdfComment comment)
    {
        var rows = new List<CommentEntry> { new(comment, isReply: false) };
        var pending = new Stack<PdfComment>(comment.Replies.Reverse());
        while (pending.TryPop(out var reply))
        {
            rows.Add(new CommentEntry(reply, isReply: true));
            foreach (var next in reply.Replies.Reverse())
                pending.Push(next);
        }
        return rows;
    }

    private static byte Channel(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);

    /// <summary>
    /// The annotation's text, or a stamp's name. Excise writes a mark's kind as its /Contents when it
    /// has nothing better ("Square"); repeating it under a row that already says so is noise.
    /// </summary>
    private static string TextOf(PdfAnnotation annotation)
    {
        var text = (annotation.Contents ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
        if (text.Length == 0 && annotation.Subtype == PdfAnnotationSubtype.Stamp)
            text = annotation.IconName ?? string.Empty;
        return string.Equals(text, annotation.Subtype.ToString(), StringComparison.OrdinalIgnoreCase) ? string.Empty : text;
    }

    private static string KindOf(PdfAnnotation annotation) => annotation.Subtype switch
    {
        PdfAnnotationSubtype.Text => Strings.Note,
        PdfAnnotationSubtype.FreeText => Strings.TextBox,
        PdfAnnotationSubtype.StrikeOut => Strings.Strikethrough,
        PdfAnnotationSubtype.PolyLine => Strings.Polyline,
        PdfAnnotationSubtype.Ink => Strings.Drawing,
        PdfAnnotationSubtype.Caret => Strings.Insertion,
        PdfAnnotationSubtype.FileAttachment => Strings.Attachment,
        PdfAnnotationSubtype.Line when annotation.LineEndings is ("None", "None") or null => Strings.Line,
        PdfAnnotationSubtype.Line => Strings.Arrow,
        var subtype => subtype.ToString(),
    };
}
