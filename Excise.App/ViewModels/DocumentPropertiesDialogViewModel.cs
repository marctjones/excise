using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive;
using Excise.App.Services;
using Excise.Core.Authoring;
using Excise.Core.Document;
using Excise.Core.Primitives;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>The four Info entries Document Properties edits (#2498).</summary>
internal sealed record DocumentDescription(string Title, string Author, string Subject, string Keywords)
{
    public static DocumentDescription Of(PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new(document.Title ?? string.Empty, document.Author ?? string.Empty,
            document.Subject ?? string.Empty, document.Keywords ?? string.Empty);
    }

    /// <summary>Write the entries that differ from <paramref name="current"/> into <paramref name="document"/>'s Info.</summary>
    public void ApplyTo(PdfDocument document, DocumentDescription current)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(current);
        if (Title != current.Title) document.SetTitle(Title);
        if (Author != current.Author) document.SetAuthor(Author);
        if (Subject != current.Subject) document.SetSubject(Subject);
        if (Keywords != current.Keywords) document.SetKeywords(Keywords);
        // #2501: an XMP packet repeats these, and readers that prefer it would show the old ones.
        document.SyncXmpDescription(DateTimeOffset.Now);
    }
}

/// <summary>One read-only line of Document Properties: a label and its value.</summary>
internal sealed record DocumentPropertyRow(string Label, string Value);

/// <summary>
/// The Document Properties dialog (#2498): title, author, subject and keywords, which can be
/// edited, and what the file is (application, producer, dates, PDF version, pages, page size,
/// file size, security), which cannot.
/// </summary>
internal sealed class DocumentPropertiesDialogViewModel : ReactiveObject
{
    private string _title;
    private string _author;
    private string _subject;
    private string _keywords;

    public DocumentPropertiesDialogViewModel(
        DocumentDescription description, IReadOnlyList<DocumentPropertyRow> details, bool canEdit)
    {
        ArgumentNullException.ThrowIfNull(description);
        Original = description;
        Details = details ?? throw new ArgumentNullException(nameof(details));
        CanEdit = canEdit;
        _title = description.Title;
        _author = description.Author;
        _subject = description.Subject;
        _keywords = description.Keywords;

        ConfirmCommand = ReactiveCommand.Create(() =>
        {
            Confirmed = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        });
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>The description as the document held it when the dialog opened.</summary>
    public DocumentDescription Original { get; }

    /// <summary>The read-only facts, in display order.</summary>
    public IReadOnlyList<DocumentPropertyRow> Details { get; }

    /// <summary>False when the document's restrictions refuse changes; the fields are then read-only.</summary>
    public bool CanEdit { get; }

    public bool IsReadOnly => !CanEdit;

    public string Title
    {
        get => _title;
        set => this.RaiseAndSetIfChanged(ref _title, value ?? string.Empty);
    }

    public string Author
    {
        get => _author;
        set => this.RaiseAndSetIfChanged(ref _author, value ?? string.Empty);
    }

    public string Subject
    {
        get => _subject;
        set => this.RaiseAndSetIfChanged(ref _subject, value ?? string.Empty);
    }

    public string Keywords
    {
        get => _keywords;
        set => this.RaiseAndSetIfChanged(ref _keywords, value ?? string.Empty);
    }

    /// <summary>The description as the user left it, trimmed.</summary>
    public DocumentDescription Edited => new(Title.Trim(), Author.Trim(), Subject.Trim(), Keywords.Trim());

    /// <summary>True when OK was chosen and a field changed.</summary>
    public bool HasChanges => Confirmed && CanEdit && Edited != Original;

    /// <summary>True when the user chose OK rather than Cancel.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>Raised when the dialog should close; the window's code-behind closes it (#1992).</summary>
    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    /// <summary>
    /// The read-only facts about <paramref name="document"/>, opened from <paramref name="filePath"/>
    /// (null or empty when it has no file).
    /// </summary>
    public static IReadOnlyList<DocumentPropertyRow> DescribeFile(
        PdfDocument document, string? filePath, bool hasOpenPassword)
    {
        ArgumentNullException.ThrowIfNull(document);
        var rows = new List<DocumentPropertyRow>();
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                rows.Add(new DocumentPropertyRow(label, value.Trim()));
        }

        Add(Strings.Application, document.Creator);
        Add(Strings.PDFProducer, document.Producer);
        Add(Strings.Created, FormatDate(document.Info?.ResolveString(document, "CreationDate")));
        Add(Strings.Modified2, FormatDate(document.Info?.ResolveString(document, "ModDate")));
        Add(Strings.PDFVersion, document.Version);
        Add(Strings.Pages, document.PageCount.ToString("N0", CultureInfo.CurrentCulture));
        Add(Strings.PageSize, DescribePageSize(document));
        if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
            Add(Strings.FileSize, MainWindowViewModel.FormatFileSize(new FileInfo(filePath).Length));
        Add(Strings.Security, DescribeSecurity(document, hasOpenPassword));
        if (document.IsEncrypted)
        {
            var denied = DocumentRestrictions.Denied(document.Permissions);
            Add(Strings.Restrictions, denied.Count == 0 ? Strings.None : DocumentRestrictions.Describe(denied));
        }
        return rows;
    }

    /// <summary>The first page's size, named when it is a common paper size; notes when pages differ.</summary>
    internal static string DescribePageSize(PdfDocument document)
    {
        if (document.PageCount == 0)
            return string.Empty;

        var first = document.GetPage(1);
        var (width, height) = (first.VisualWidth, first.VisualHeight);
        var text = FormatPageSize(width, height);
        for (var n = 2; n <= document.PageCount; n++)
        {
            var page = document.GetPage(n);
            if (Math.Abs(page.VisualWidth - width) > 1 || Math.Abs(page.VisualHeight - height) > 1)
                return UiText.Format(Strings.OtherPagesDiffer, text);
        }
        return text;
    }

    internal static string FormatPageSize(double widthPoints, double heightPoints)
    {
        var portrait = new PageSize(Math.Min(widthPoints, heightPoints), Math.Max(widthPoints, heightPoints));
        var named = new (string Name, PageSize Size, bool Metric)[]
        {
            (Strings.Letter, PageSize.Letter, false),
            (Strings.Legal, PageSize.Legal, false),
            ("A4", PageSize.A4, true),
            ("A3", PageSize.A3, true),
            ("A5", PageSize.A5, true),
        }.FirstOrDefault(n => Math.Abs(n.Size.Width - portrait.Width) <= 2 && Math.Abs(n.Size.Height - portrait.Height) <= 2);

        var metric = named.Name != null ? named.Metric : RegionInfo.CurrentRegion.IsMetric;
        var size = metric
            ? UiText.Format(Strings.Mm2, Millimetres(widthPoints), Millimetres(heightPoints))
            : UiText.Format(Strings.In3, Inches(widthPoints), Inches(heightPoints));
        return named.Name != null ? $"{size} ({named.Name})" : size;

        static string Millimetres(double points) =>
            Math.Round(points / 72 * 25.4).ToString("0", CultureInfo.CurrentCulture);
        static string Inches(double points) =>
            Math.Round(points / 72, 2).ToString("0.##", CultureInfo.CurrentCulture);
    }

    internal static string DescribeSecurity(PdfDocument document, bool hasOpenPassword) =>
        !document.IsEncrypted ? Strings.None
        : hasOpenPassword ? Strings.EncryptedPasswordToOpen
        : Strings.EncryptedNoPasswordToOpen;

    internal static string? FormatDate(string? raw) =>
        PdfDate.Parse(raw) is { } date
            ? date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
            : raw is { Length: > 0 } ? raw : null;
}
