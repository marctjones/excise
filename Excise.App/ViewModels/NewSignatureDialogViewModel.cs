using Avalonia;
using Avalonia.Media;
using Excise.App.Services;
using Excise.App.Services.Host;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// The New Signature window (#2587): draw, type or import a picture of a signature or initials. It
/// makes the picture and nothing else; the caller reads <see cref="Result"/> and saves or places it.
/// </summary>
internal sealed class NewSignatureDialogViewModel : ReactiveObject
{
    internal const int DrawTab = 0;
    internal const int TypeTab = 1;
    internal const int ImportTab = 2;

    /// <summary>Ballpoint blue: dark enough to survive a black-and-white copy.</summary>
    internal static readonly Color BlueInk = Color.FromRgb(0x12, 0x2B, 0x8F);
    internal static readonly Color BlackInk = Color.FromRgb(0x11, 0x11, 0x11);

    private readonly IFilePicker _filePicker;
    private string? _importPath;
    private DecodedStampImage? _typed;
    private DecodedStampImage? _imported;

    /// <param name="initials">Initials rather than a full signature.</param>
    /// <param name="placing">The picture goes onto the page next; otherwise it is only saved.</param>
    public NewSignatureDialogViewModel(IFilePicker filePicker, bool initials, bool placing)
    {
        _filePicker = filePicker;
        IsInitials = initials;
        IsPlacing = placing;

        AddStrokeCommand = ReactiveCommand.Create<IReadOnlyList<Point>>(stroke => SetStrokes([.. Strokes, stroke]));
        UndoStrokeCommand = ReactiveCommand.Create(() => SetStrokes(Strokes.SkipLast(1).ToList()));
        ClearStrokesCommand = ReactiveCommand.Create(() => SetStrokes([]));
        ImportCommand = ReactiveCommand.CreateFromTask(ImportAsync);
        ConfirmCommand = ReactiveCommand.Create(Confirm);
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    public bool IsInitials { get; }

    /// <summary>Whether the picture goes onto the page next.</summary>
    public bool IsPlacing { get; }

    public string Title => IsInitials ? "New Initials" : "New Signature";

    public string Explanation =>
        $"This is a picture of your {(IsInitials ? "initials" : "signature")}, not a certificate signature. " +
        "Excise saves it in your user account and never sends it anywhere.";

    public string TypePrompt => IsInitials ? "Your initials" : "Your name";

    private int _selectedTab;
    public int SelectedTab
    {
        get => _selectedTab;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedTab, value);
            RaiseCanConfirm();
        }
    }

    // ── Ink: for drawing and typing ─────────────────────────────────────────

    private bool _isBlueInk;
    public bool IsBlueInk
    {
        get => _isBlueInk;
        set
        {
            this.RaiseAndSetIfChanged(ref _isBlueInk, value);
            this.RaisePropertyChanged(nameof(IsBlackInk));
            this.RaisePropertyChanged(nameof(Ink));
            RefreshTyped();
        }
    }

    public bool IsBlackInk
    {
        get => !IsBlueInk;
        set => IsBlueInk = !value;
    }

    public Color Ink => IsBlueInk ? BlueInk : BlackInk;

    // ── Draw ────────────────────────────────────────────────────────────────

    /// <summary>The strokes drawn so far, in the drawing area's units.</summary>
    public IReadOnlyList<IReadOnlyList<Point>> Strokes { get; private set; } = [];

    public bool HasStrokes => Strokes.Count > 0;

    private void SetStrokes(IReadOnlyList<IReadOnlyList<Point>> strokes)
    {
        Strokes = strokes;
        this.RaisePropertyChanged(nameof(Strokes));
        this.RaisePropertyChanged(nameof(HasStrokes));
        RaiseCanConfirm();
    }

    // ── Type ────────────────────────────────────────────────────────────────

    private string _typedText = string.Empty;
    public string TypedText
    {
        get => _typedText;
        set
        {
            this.RaiseAndSetIfChanged(ref _typedText, value ?? string.Empty);
            RefreshTyped();
        }
    }

    public IImage? TypedPreview { get; private set; }

    /// <summary>Which letters the font lacks; null when it has them all.</summary>
    public string? TypedProblem { get; private set; }

    private void RefreshTyped()
    {
        var missing = SignaturePictures.MissingLetters(TypedText);
        TypedProblem = missing.Count == 0
            ? null
            : $"The handwriting font has no {string.Join(" ", missing.Take(8))}. Use Draw instead.";
        _typed = missing.Count == 0 ? SignaturePictures.FromText(TypedText, Ink) : null;
        TypedPreview = _typed == null ? null : SignaturePictures.ToPreview(_typed);
        this.RaisePropertyChanged(nameof(TypedProblem));
        this.RaisePropertyChanged(nameof(TypedPreview));
        RaiseCanConfirm();
    }

    // ── Import ──────────────────────────────────────────────────────────────

    private bool _removesPaper = true;

    /// <summary>Make the white paper of a scan or photo clear, keeping the ink.</summary>
    public bool RemovesPaper
    {
        get => _removesPaper;
        set
        {
            if (_removesPaper == value)
                return;
            this.RaiseAndSetIfChanged(ref _removesPaper, value);
            if (_importPath is { } path)
                _ = LoadImportAsync(path);
        }
    }

    public IImage? ImportPreview { get; private set; }

    /// <summary>Why the chosen file cannot be used; null when it can.</summary>
    public string? ImportProblem { get; private set; }

    private async Task ImportAsync()
    {
        var files = await _filePicker.OpenFilesAsync(new OpenFilesRequest
        {
            Title = "Choose a picture of your signature",
            Filters = [FilePickerFilters.Images],
        });
        if (files.Count > 0)
            await LoadImportAsync(files[0]);
    }

    internal async Task LoadImportAsync(string path)
    {
        _importPath = path;
        var removePaper = RemovesPaper;
        DecodedStampImage? picture;
        try
        {
            picture = await Task.Run(() => SignaturePictures.FromFile(path, removePaper));
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            picture = null;
        }
        // Another file or setting was chosen meanwhile.
        if (_importPath != path || RemovesPaper != removePaper)
            return;

        _imported = picture;
        ImportPreview = picture == null ? null : SignaturePictures.ToPreview(picture);
        ImportProblem = picture == null
            ? $"Excise can't find a signature in “{Path.GetFileName(path)}”. Choose a PNG, JPEG or similar picture."
            : null;
        this.RaisePropertyChanged(nameof(ImportPreview));
        this.RaisePropertyChanged(nameof(ImportProblem));
        RaiseCanConfirm();
    }

    // ── Finishing ───────────────────────────────────────────────────────────

    private bool _keepsForNextTime = true;

    /// <summary>Save the picture; otherwise it is placed once and forgotten.</summary>
    public bool KeepsForNextTime
    {
        get => _keepsForNextTime;
        set
        {
            this.RaiseAndSetIfChanged(ref _keepsForNextTime, value);
            this.RaisePropertyChanged(nameof(ConfirmText));
        }
    }

    public string ConfirmText => !IsPlacing ? "Save" : KeepsForNextTime ? "Save and Place" : "Place";

    public bool CanConfirm => SelectedTab switch
    {
        DrawTab => HasStrokes,
        TypeTab => _typed != null,
        _ => _imported != null,
    };

    private void RaiseCanConfirm() => this.RaisePropertyChanged(nameof(CanConfirm));

    /// <summary>The finished picture; null when the window was cancelled.</summary>
    public DecodedStampImage? Result { get; private set; }

    /// <summary>What to call it in the list of saved signatures.</summary>
    public string SuggestedName => SelectedTab == TypeTab ? TypedText.Trim() : IsInitials ? "Initials" : "Signature";

    private void Confirm()
    {
        Result = SelectedTab switch
        {
            DrawTab => SignaturePictures.FromStrokes(Strokes, Ink),
            TypeTab => _typed,
            _ => _imported,
        };
        if (Result != null)
            CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised when the window should close.</summary>
    public event EventHandler? CloseRequested;

    public ReactiveCommand<IReadOnlyList<Point>, Unit> AddStrokeCommand { get; }
    public ReactiveCommand<Unit, Unit> UndoStrokeCommand { get; }
    public ReactiveCommand<Unit, Unit> ClearStrokesCommand { get; }
    public ReactiveCommand<Unit, Unit> ImportCommand { get; }
    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }
    public ReactiveCommand<Unit, Unit> CancelCommand { get; }
}
