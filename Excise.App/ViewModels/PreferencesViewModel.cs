using Excise.App.Models;
using Excise.Core.Redaction;
using ReactiveUI;
using System;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

internal class PreferencesViewModel : ViewModelBase
{
    private Excise.Core.Text.ReadingOrderStrategy _readingOrderStrategy =
        Excise.Core.Text.ReadingOrderStrategy.ColumnAware;
    private Excise.Core.Text.WhitespaceMode _whitespaceMode =
        Excise.Core.Text.WhitespaceMode.Smart;
    private RedactionPreferences _redactionPreferences = new();
    private Excise.App.Services.Printing.PrintScalingMode _printScaling =
        Excise.App.Services.Printing.PrintScalingMode.ShrinkOversized;

    // Performance (Balanced until loaded). #2412: one choice; the values stay internal.
    private PerformancePreset _performancePreset = PerformancePreset.Balanced;
    private PerformanceSettings _loadedPerformance = PerformanceSettings.Balanced;

    public PreferencesViewModel()
    {
        CloseCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
        ResetToDefaultsCommand = ReactiveCommand.CreateFromTask(ResetToDefaultsConfirmedAsync);
    }

    // ── Documents (#1463) ────────────────────────────────────────────────────

    private DocumentOpenMode _documentOpenMode = DocumentOpenMode.Automatic;

    /// <summary>Where a document opens when the window already shows one.</summary>
    public DocumentOpenMode[] DocumentOpenModeOptions { get; } =
    [
        DocumentOpenMode.Automatic,
        DocumentOpenMode.NewWindow,
        DocumentOpenMode.NewTab,
        DocumentOpenMode.ReplaceCurrent,
    ];

    public DocumentOpenMode SelectedDocumentOpenMode
    {
        get => _documentOpenMode;
        set => this.RaiseAndSetIfChanged(ref _documentOpenMode, value);
    }

    // ── Appearance (#2002) ───────────────────────────────────────────────────

    private AppearanceMode _appearance = AppearanceMode.System;

    public AppearanceMode[] AppearanceOptions { get; } =
    [
        AppearanceMode.System,
        AppearanceMode.Light,
        AppearanceMode.Dark,
    ];

    public AppearanceMode SelectedAppearance
    {
        get => _appearance;
        set => this.RaiseAndSetIfChanged(ref _appearance, value);
    }

    // ── Language (#2947) ─────────────────────────────────────────────────────

    private InterfaceLanguage _language;

    public InterfaceLanguage[] LanguageOptions { get; } = Enum.GetValues<InterfaceLanguage>();

    public InterfaceLanguage SelectedLanguage
    {
        get => _language;
        set => this.RaiseAndSetIfChanged(ref _language, value);
    }

    // ── Forms (#1570) ────────────────────────────────────────────────────────

    private bool _runFormCalc = true;

    /// <summary>Run a dynamic XFA form's calculations and scripts.</summary>
    public bool RunFormCalc
    {
        get => _runFormCalc;
        set => this.RaiseAndSetIfChanged(ref _runFormCalc, value);
    }

    private bool _keepUnsavedWork = true;

    /// <summary>Keep unsaved work on disk against a crash (#2664). Turning it off deletes every copy at once.</summary>
    public bool KeepUnsavedWork
    {
        get => _keepUnsavedWork;
        set => this.RaiseAndSetIfChanged(ref _keepUnsavedWork, value);
    }

    private bool _openNotesOnHover;

    /// <summary>Open a note's card while the pointer rests on its icon (#2455). Off by default.</summary>
    public bool OpenNotesOnHover
    {
        get => _openNotesOnHover;
        set => this.RaiseAndSetIfChanged(ref _openNotesOnHover, value);
    }

    private bool _reduceMotion;

    /// <summary>Show panels and button states at once instead of fading them (#2546).</summary>
    public bool ReduceMotion
    {
        get => _reduceMotion;
        set => this.RaiseAndSetIfChanged(ref _reduceMotion, value);
    }

    private bool _translucentSidebar;

    /// <summary>Let the desktop show softly through the sidebar (#2545). Off by default.</summary>
    public bool TranslucentSidebar
    {
        get => _translucentSidebar;
        set => this.RaiseAndSetIfChanged(ref _translucentSidebar, value);
    }

    /// <summary>The setting is offered only where the system can draw the effect.</summary>
    public bool IsTranslucentSidebarSupported => Services.AppearanceService.SupportsTranslucency;

    private string _commentAuthorName = string.Empty;

    /// <summary>The author written into new comments (#2509). Empty, the default, writes none.</summary>
    public string CommentAuthorName
    {
        get => _commentAuthorName;
        set => this.RaiseAndSetIfChanged(ref _commentAuthorName, value ?? string.Empty);
    }

    private bool _enforceDocumentRestrictions;

    /// <summary>Refuse what a document's /P restrictions deny (#2409). Off by default.</summary>
    public bool EnforceDocumentRestrictions
    {
        get => _enforceDocumentRestrictions;
        set => this.RaiseAndSetIfChanged(ref _enforceDocumentRestrictions, value);
    }

    private bool _fasterPageTurns = true;

    /// <summary>macOS: show a page turn without waiting for the next display refresh (#2526). On by default.</summary>
    public bool FasterPageTurns
    {
        get => _fasterPageTurns;
        set => this.RaiseAndSetIfChanged(ref _fasterPageTurns, value);
    }

    /// <summary>The setting exists only on macOS.</summary>
    public bool ShowFasterPageTurns { get; } = OperatingSystem.IsMacOS();

    // ── Performance ──────────────────────────────────────────────────────────

    /// <summary>The three choices, Lean to Responsive; Custom is never offered (#2412).</summary>
    public PerformancePreset[] PerformancePresetOptions { get; } = PerformanceSettings.NamedPresets;

    /// <summary>
    /// The resource-use choice shown. Values set by hand in the settings file show as their
    /// nearest choice and are kept until the user picks another one.
    /// </summary>
    public PerformancePreset SelectedPerformancePreset
    {
        get => _performancePreset;
        set
        {
            if (value == PerformancePreset.Custom)
                return;
            this.RaiseAndSetIfChanged(ref _performancePreset, value);
            this.RaisePropertyChanged(nameof(PerformancePresetDescription));
        }
    }

    /// <summary>What the user notices with the selected choice, in one sentence.</summary>
    public string PerformancePresetDescription => DescribePreset(_performancePreset);

    internal static string DescribePreset(PerformancePreset preset) => preset switch
    {
        PerformancePreset.Lean => Strings.UsesTheLeastMemoryAndCPU,
        PerformancePreset.Responsive => Strings.PagesAndThumbnailsYouGoBack,
        _ => Strings.QuickPageTurnsWithModerateMemory,
    };

    /// <summary>The performance values to apply: the chosen preset's, or the loaded hand-set ones while it is unchanged.</summary>
    public PerformanceSettings BuildPerformanceSettings() =>
        _loadedPerformance.DetectPreset() == PerformancePreset.Custom
        && _loadedPerformance.NearestPreset() == _performancePreset
            ? _loadedPerformance
            : PerformanceSettings.For(_performancePreset);

    private void SetPerformanceFields(PerformanceSettings settings)
    {
        _loadedPerformance = settings;
        SelectedPerformancePreset = settings.NearestPreset();
    }

    // Text-selection reading-order strategy (#774).
    // Enum.GetValues<T>() rather than the Type overload: the latter carries
    // [RequiresDynamicCode] and warns IL3050 under AOT, because it may have to
    // build the array type at runtime. The generic form is resolved statically
    // and is what ships now that macOS and Linux publish Native AOT (#906).
    public Excise.Core.Text.ReadingOrderStrategy[] ReadingOrderStrategyOptions { get; } =
        System.Enum.GetValues<Excise.Core.Text.ReadingOrderStrategy>();

    public Excise.Core.Text.ReadingOrderStrategy SelectedReadingOrderStrategy
    {
        get => _readingOrderStrategy;
        set => this.RaiseAndSetIfChanged(ref _readingOrderStrategy, value);
    }

    // Copied-text whitespace mode (paragraph/list-aware Smart vs LineFaithful).
    // Enum.GetValues<T>() rather than the Type overload: the latter carries
    // [RequiresDynamicCode] and warns IL3050 under AOT, because it may have to
    // build the array type at runtime. The generic form is resolved statically
    // and is what ships now that macOS and Linux publish Native AOT (#906).
    public Excise.Core.Text.WhitespaceMode[] WhitespaceModeOptions { get; } =
        System.Enum.GetValues<Excise.Core.Text.WhitespaceMode>();

    public Excise.Core.Text.WhitespaceMode SelectedWhitespaceMode
    {
        get => _whitespaceMode;
        set => this.RaiseAndSetIfChanged(ref _whitespaceMode, value);
    }

    // Per-carrier redaction policy (#1188/#1169). The same AOT-safe
    // Enum.GetValues<T>() form as the two above.
    public Excise.Core.Redaction.CarrierScrubMode[] CarrierScrubModeOptions { get; } =
        System.Enum.GetValues<Excise.Core.Redaction.CarrierScrubMode>();

    // Redaction output profile (#1586). AOT-safe Enum.GetValues<T>().
    public Excise.Core.Redaction.RedactionProfile[] RedactionProfileOptions { get; } =
        System.Enum.GetValues<Excise.Core.Redaction.RedactionProfile>();

    // Redaction width / box policy (#1189). AOT-safe Enum.GetValues<T>().
    public Excise.Core.Redaction.WidthPolicy[] WidthPolicyOptions { get; } =
        System.Enum.GetValues<Excise.Core.Redaction.WidthPolicy>();

    /// <summary>
    /// The dialog's own copy of the redaction preferences (#1840): the controls
    /// bind into it, and Save hands the main view model a copy of it.
    /// </summary>
    public RedactionPreferences RedactionPreferences
    {
        get => _redactionPreferences;
        set
        {
            this.RaiseAndSetIfChanged(ref _redactionPreferences, value);
            RaiseRedactionFields();
        }
    }

    // #2000: the controls bind these flat properties, not RedactionPreferences.X.
    // The record raises nothing when a field changes, so with changes applied as
    // they are made a binding into it would never tell anyone; a switch to the
    // Maximum profile would then wait for the close flush alone. Each setter
    // writes into the same record and raises, so the change applies at once.
    public Excise.Core.Redaction.RedactionProfile RedactionProfile
    {
        get => _redactionPreferences.Profile;
        set { if (_redactionPreferences.Profile == value) return; _redactionPreferences.Profile = value; this.RaisePropertyChanged(); }
    }

    public Excise.Core.Redaction.WidthPolicy RedactionWidth
    {
        get => _redactionPreferences.Width;
        set { if (_redactionPreferences.Width == value) return; _redactionPreferences.Width = value; this.RaisePropertyChanged(); }
    }

    public Excise.Core.Redaction.CarrierScrubMode RedactionLinkUriPolicy
    {
        get => _redactionPreferences.LinkUriPolicy;
        set { if (_redactionPreferences.LinkUriPolicy == value) return; _redactionPreferences.LinkUriPolicy = value; this.RaisePropertyChanged(); }
    }

    public Excise.Core.Redaction.CarrierScrubMode RedactionMetadataPolicy
    {
        get => _redactionPreferences.MetadataPolicy;
        set { if (_redactionPreferences.MetadataPolicy == value) return; _redactionPreferences.MetadataPolicy = value; this.RaisePropertyChanged(); }
    }

    private void RaiseRedactionFields()
    {
        this.RaisePropertyChanged(nameof(RedactionProfile));
        this.RaisePropertyChanged(nameof(RedactionWidth));
        this.RaisePropertyChanged(nameof(RedactionLinkUriPolicy));
        this.RaisePropertyChanged(nameof(RedactionMetadataPolicy));
    }

    // Print page scaling (#1545). AOT-safe Enum.GetValues<T>().
    public Excise.App.Services.Printing.PrintScalingMode[] PrintScalingOptions { get; } =
        System.Enum.GetValues<Excise.App.Services.Printing.PrintScalingMode>();

    public Excise.App.Services.Printing.PrintScalingMode SelectedPrintScaling
    {
        get => _printScaling;
        set => this.RaiseAndSetIfChanged(ref _printScaling, value);
    }

    /// <summary>Print whole pages as pictures (#2374).</summary>
    public bool PrintAsImage
    {
        get => _printAsImage;
        set => this.RaiseAndSetIfChanged(ref _printAsImage, value);
    }

    private bool _printAsImage;

    /// <summary>Windows always gets pictures of the pages, so there is nothing to choose.</summary>
    public bool OffersPrintAsImage { get; } = !System.OperatingSystem.IsWindows();

    // Commands
    public ReactiveCommand<Unit, Unit> CloseCommand { get; }
    public ReactiveCommand<Unit, Unit> ResetToDefaultsCommand { get; }

    /// <summary>Raised by <see cref="CloseCommand"/>; the window closes, flushing first.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Applies and persists every value, on the UI thread (#2000: changes apply
    /// as they are made). Wired to MainWindowViewModel.ApplySavedPreferences: the
    /// one path the old Save button used, so what is written is unchanged; only
    /// when it is written changed.
    /// </summary>
    internal Action? ApplyRequested { get; set; }

    /// <summary>Asks before Reset to Defaults; null resets without asking (tests).</summary>
    internal Func<Task<bool>>? ConfirmReset { get; set; }

    /// <summary>Apply now: the window calls this after a change settles, and always on close.</summary>
    internal void ApplyNow()
    {
        Assistant?.Save();
        ApplyRequested?.Invoke();
    }

    /// <summary>The name of the assistant's heading in the window.</summary>
    internal const string AssistantSection = "SectionAssistant";

    /// <summary>The heading to open at, or null for the top.</summary>
    internal string? StartSection { get; init; }

    private readonly AssistantPreferencesViewModel? _assistant;

    /// <summary>The assistant's settings, or null where there is no assistant.</summary>
    public AssistantPreferencesViewModel? Assistant
    {
        get => _assistant;
        init
        {
            _assistant = value;
            if (value != null)
                value.SettingsChanged += (_, _) => this.RaisePropertyChanged(nameof(Assistant));
        }
    }

    /// <summary>Properties that report state rather than hold a preference; changing them applies nothing.</summary>
    internal static bool IsReadout(string? propertyName) =>
        propertyName is nameof(PerformancePresetDescription);

    private async Task ResetToDefaultsConfirmedAsync()
    {
        if (ConfirmReset != null && !await ConfirmReset())
            return;
        ResetToDefaults();
    }

    private void ResetToDefaults()
    {
        SelectedReadingOrderStrategy = Excise.Core.Text.ReadingOrderStrategy.ColumnAware;
        SelectedWhitespaceMode = Excise.Core.Text.WhitespaceMode.Smart;
        // #2464: the matching and attachment choices are made in the Apply Redactions dialog, not here, so
        // Reset to Defaults leaves them as the user last chose them there.
        var kept = RedactionPreferences;
        RedactionPreferences = new()
        {
            WholeWord = kept.WholeWord,
            MatchHyphenAsSpace = kept.MatchHyphenAsSpace,
            MatchClosedCompounds = kept.MatchClosedCompounds,
            IgnoreAccents = kept.IgnoreAccents,
            MatchWordForms = kept.MatchWordForms,
            KeepAttachments = kept.KeepAttachments,
        };
        SelectedPrintScaling = Excise.App.Services.Printing.PrintScalingMode.ShrinkOversized;
        PrintAsImage = false;
        SetPerformanceFields(PerformanceSettings.Balanced);
        SelectedDocumentOpenMode = DocumentOpenMode.Automatic;
        SelectedAppearance = AppearanceMode.System;
        SelectedLanguage = InterfaceLanguage.Computer;
        RunFormCalc = true;
        KeepUnsavedWork = true;
        OpenNotesOnHover = false;
        ReduceMotion = false;
        TranslucentSidebar = false;
        CommentAuthorName = string.Empty;
        EnforceDocumentRestrictions = false;
        FasterPageTurns = true;
        Assistant?.Reset();
    }

    public void LoadFromMainViewModel(MainWindowViewModel mainViewModel)
    {
        SelectedReadingOrderStrategy = mainViewModel.ReadingOrderStrategy;
        SelectedWhitespaceMode = mainViewModel.WhitespaceMode;
        RedactionPreferences = mainViewModel.RedactionPreferences with { };
        SelectedPrintScaling = mainViewModel.PrintScaling;
        PrintAsImage = mainViewModel.PrintAsImage;
        SetPerformanceFields(mainViewModel.PerformanceSettings);
        SelectedDocumentOpenMode = mainViewModel.DocumentOpenMode;
        SelectedAppearance = mainViewModel.Appearance;
        SelectedLanguage = mainViewModel.Language;
        RunFormCalc = mainViewModel.RunFormCalc;
        KeepUnsavedWork = mainViewModel.KeepUnsavedWork;
        OpenNotesOnHover = mainViewModel.OpenNotesOnHover;
        ReduceMotion = mainViewModel.ReduceMotion;
        TranslucentSidebar = mainViewModel.TranslucentSidebar;
        CommentAuthorName = mainViewModel.CommentAuthorName;
        EnforceDocumentRestrictions = mainViewModel.EnforceDocumentRestrictionsPreference;
        FasterPageTurns = mainViewModel.FasterPageTurns;
    }

    public void SaveToMainViewModel(MainWindowViewModel mainViewModel)
    {
        mainViewModel.ReadingOrderStrategy = SelectedReadingOrderStrategy;
        mainViewModel.WhitespaceMode = SelectedWhitespaceMode;
        mainViewModel.RedactionPreferences = RedactionPreferences with { };
        mainViewModel.PrintScaling = SelectedPrintScaling;
        mainViewModel.PrintAsImage = PrintAsImage;
        mainViewModel.ApplyPerformanceSettings(BuildPerformanceSettings());
        mainViewModel.DocumentOpenMode = SelectedDocumentOpenMode;
        mainViewModel.Appearance = SelectedAppearance;
        mainViewModel.Language = SelectedLanguage;
        mainViewModel.RunFormCalc = RunFormCalc;
        mainViewModel.KeepUnsavedWork = KeepUnsavedWork;
        mainViewModel.OpenNotesOnHover = OpenNotesOnHover;
        mainViewModel.ReduceMotion = ReduceMotion;
        mainViewModel.TranslucentSidebar = TranslucentSidebar;
        mainViewModel.CommentAuthorName = CommentAuthorName;
        mainViewModel.EnforceDocumentRestrictionsPreference = EnforceDocumentRestrictions;
        mainViewModel.FasterPageTurns = FasterPageTurns;
        mainViewModel.Assistant.Refresh();
    }
}
