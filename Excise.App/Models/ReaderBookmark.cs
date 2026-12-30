using Excise.Objects.Primitives;
using ReactiveUI;

namespace Excise.App.Models;

/// <summary>
/// One of the reader's own bookmarks (#2379): a page, and a name when the reader gave one. It lives
/// in the app's data, never in the PDF.
/// </summary>
internal sealed class ReaderBookmark : ReactiveObject
{
    private int _pageNumber;
    private string _name;
    private string _pageLabel;
    private bool _isRenaming;
    private string _editedName = string.Empty;

    internal ReaderBookmark(int pageNumber, string name, string pageLabel, PdfDictionary? pageIdentity)
    {
        _pageNumber = pageNumber;
        _name = name;
        _pageLabel = pageLabel;
        PageIdentity = pageIdentity;
    }

    /// <summary>The page's node, so the bookmark follows the page when pages move.</summary>
    internal PdfDictionary? PageIdentity { get; set; }

    /// <summary>1-based; 0 while the page is removed (Undo can bring it back).</summary>
    public int PageNumber => _pageNumber;

    /// <summary>The reader's name for it; empty when they gave none.</summary>
    public string Name
    {
        get => _name;
        internal set
        {
            this.RaiseAndSetIfChanged(ref _name, value);
            RaiseTexts();
        }
    }

    /// <summary>The row's text: the name, or the page.</summary>
    public string Heading => HasName ? _name : UiText.Format(Strings.Page2, _pageLabel);

    /// <summary>Beside a name, so a named bookmark still says where it goes.</summary>
    public string PageText => $"p. {_pageLabel}";

    public bool HasName => _name.Length > 0;

    /// <summary>What a screen reader announces for the row.</summary>
    public string AutomationName => HasName ? UiText.Format(Strings.Page4, _name, _pageLabel) : Heading;

    /// <summary>The row shows a text box for its name.</summary>
    public bool IsRenaming
    {
        get => _isRenaming;
        internal set => this.RaiseAndSetIfChanged(ref _isRenaming, value);
    }

    /// <summary>The name being typed.</summary>
    public string EditedName
    {
        get => _editedName;
        set => this.RaiseAndSetIfChanged(ref _editedName, value ?? string.Empty);
    }

    internal void MoveTo(int pageNumber, string pageLabel)
    {
        _pageNumber = pageNumber;
        _pageLabel = pageLabel;
        this.RaisePropertyChanged(nameof(PageNumber));
        RaiseTexts();
    }

    private void RaiseTexts()
    {
        this.RaisePropertyChanged(nameof(Heading));
        this.RaisePropertyChanged(nameof(PageText));
        this.RaisePropertyChanged(nameof(HasName));
        this.RaisePropertyChanged(nameof(AutomationName));
    }
}
