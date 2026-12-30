namespace Excise.App.ViewModels;

/// <summary>
/// The Document menu's tools and the app's own windows. Each does its job and owns its commands; XAML and
/// the macOS menu bind to it directly.
/// </summary>
internal partial class MainWindowViewModel
{
    /// <summary>Document ▸ Bates Numbering… (#1306).</summary>
    public BatesActions Bates { get; private set; } = null!;

    /// <summary>Document ▸ Reduce File Size… (#1550).</summary>
    public ReduceFileSizeActions ReduceSize { get; private set; } = null!;

    /// <summary>
    /// Document Properties (#2498): the file's description, which can be edited, and what the file is.
    /// An edit is one undo step and counts as a change, so Save writes it.
    /// </summary>
    public DocumentPropertyActions DocumentProperties { get; private set; } = null!;

    /// <summary>Exporting and importing comments and form data.</summary>
    public FormsDataActions FormsData { get; private set; } = null!;

    /// <summary>Giving another app the document as it is on screen (#2695).</summary>
    public DocumentShareActions ShareOut { get; private set; } = null!;

    /// <summary>Saving where the open file is the app's copy of a document kept elsewhere (#2679).</summary>
    internal WriteBackActions WriteBack { get; private set; } = null!;

    /// <summary>Links on the page, and what is under the pointer.</summary>
    public LinkActions Links { get; private set; }

    /// <summary>File ▸ Preferences (#2000).</summary>
    public PreferencesActions Preferences { get; private set; } = null!;

    /// <summary>The Help menu.</summary>
    public HelpActions Help { get; private set; }
}
