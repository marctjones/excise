using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Excise.App.Services;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>One file in the Combine Files list.</summary>
internal sealed record CombineDocumentsFile(string Path, string Detail)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// The Combine Files dialog (#2489): the chosen files in the order they will be combined,
/// with Add Files, Move Up, Move Down and Remove, and the open document offered by name.
/// </summary>
internal sealed class CombineDocumentsDialogViewModel : ReactiveObject
{
    private readonly Func<Task<IReadOnlyList<string>>> _pickFiles;
    private readonly string? _openDocumentPath;
    private readonly bool _openDocumentHasUnsavedChanges;
    private readonly int _openDocumentMarkCount;
    private CombineDocumentsFile? _selectedFile;

    /// <param name="paths">The files picked, in the picker's order.</param>
    /// <param name="pickFiles">Opens the file picker for Add Files; an empty list when cancelled.</param>
    /// <param name="openDocumentPath">The open document's file, or null when there is none on disk.</param>
    /// <param name="openDocumentHasUnsavedChanges">The open document has edits its file does not hold yet.</param>
    /// <param name="openDocumentMarkCount">Areas marked for redaction in it and not applied (#2566).</param>
    public CombineDocumentsDialogViewModel(
        IEnumerable<string> paths,
        Func<Task<IReadOnlyList<string>>> pickFiles,
        string? openDocumentPath,
        bool openDocumentHasUnsavedChanges,
        int openDocumentMarkCount = 0)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _pickFiles = pickFiles ?? throw new ArgumentNullException(nameof(pickFiles));
        _openDocumentPath = string.IsNullOrEmpty(openDocumentPath) ? null : openDocumentPath;
        _openDocumentHasUnsavedChanges = openDocumentHasUnsavedChanges;
        _openDocumentMarkCount = openDocumentMarkCount;
        Add(paths);
        SelectedFile = Files.FirstOrDefault();

        Files.CollectionChanged += (_, _) => RaiseListChanged();

        // this.Changed, not WhenAnyValue: the expression overload is not trim-safe (IL2026). A list
        // change raises CanCombine, so every canExecute below re-reads on selection and list changes.
        var changes = Changed.Select(_ => Unit.Default).StartWith(Unit.Default);

        MoveUpCommand = ReactiveCommand.Create(() => Move(-1), changes.Select(_ => CanMove(-1)));
        MoveDownCommand = ReactiveCommand.Create(() => Move(+1), changes.Select(_ => CanMove(+1)));
        RemoveCommand = ReactiveCommand.Create(Remove, changes.Select(_ => SelectedFile != null));
        AddFilesCommand = ReactiveCommand.CreateFromTask(AddFilesAsync);
        AddOpenDocumentCommand = ReactiveCommand.Create(
            () => { Add([_openDocumentPath!]); SelectedFile = Files.Last(); },
            changes.Select(_ => CanAddOpenDocument));
        ConfirmCommand = ReactiveCommand.Create(() =>
        {
            Confirmed = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }, changes.Select(_ => CanCombine));
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>The files, in the order they will be combined.</summary>
    public ObservableCollection<CombineDocumentsFile> Files { get; } = [];

    public CombineDocumentsFile? SelectedFile
    {
        get => _selectedFile;
        set => this.RaiseAndSetIfChanged(ref _selectedFile, value);
    }

    /// <summary>The paths, in the order they will be combined.</summary>
    public IReadOnlyList<string> Paths => Files.Select(f => f.Path).ToArray();

    /// <summary>
    /// Combine needs two files at least, since one PDF is a copy, not a combination. One image is
    /// enough: it becomes a PDF (#2375).
    /// </summary>
    public bool CanCombine => Files.Count >= 2 || (Files.Count == 1 && ImagePages.IsImage(Files[0].Path));

    /// <summary>The line under the list: how many files, or what is still missing.</summary>
    public string Summary => Files.Count switch
    {
        0 => "Add the PDFs and images to combine.",
        1 when CanCombine => "1 image, saved as a PDF.",
        1 => "Add at least one more file.",
        _ => $"{Files.Count} files, combined from top to bottom.",
    };

    /// <summary>Shown when a document is open on disk; the button offers it by name.</summary>
    public bool ShowAddOpenDocument => _openDocumentPath != null;

    public string AddOpenDocumentLabel => _openDocumentPath == null
        ? string.Empty
        : $"Add {Path.GetFileName(_openDocumentPath)}";

    public bool CanAddOpenDocument =>
        _openDocumentPath != null && !Files.Any(f => SamePath(f.Path, _openDocumentPath));

    /// <summary>True when the user chose Combine rather than Cancel.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>Raised when the dialog should close; the window's code-behind closes it (#1992).</summary>
    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> MoveUpCommand { get; }

    public ReactiveCommand<Unit, Unit> MoveDownCommand { get; }

    public ReactiveCommand<Unit, Unit> RemoveCommand { get; }

    public ReactiveCommand<Unit, Unit> AddFilesCommand { get; }

    public ReactiveCommand<Unit, Unit> AddOpenDocumentCommand { get; }

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    private async Task AddFilesAsync()
    {
        var picked = await _pickFiles();
        if (picked.Count == 0)
            return;
        Add(picked);
        SelectedFile = Files.Last();
    }

    private void Add(IEnumerable<string> paths)
    {
        foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            var folder = Path.GetDirectoryName(path) ?? string.Empty;
            var detail = _openDocumentPath != null && SamePath(path, _openDocumentPath) ? OpenDocumentDetail(folder) : folder;
            Files.Add(new CombineDocumentsFile(path, detail));
        }
    }

    /// <summary>What the open document's saved file leaves out, else its folder.</summary>
    private string OpenDocumentDetail(string folder) => _openDocumentMarkCount switch
    {
        1 => "The saved file: unsaved changes and 1 redaction mark are not included",
        > 1 => $"The saved file: unsaved changes and {_openDocumentMarkCount} redaction marks are not included",
        _ => _openDocumentHasUnsavedChanges ? "The saved file: unsaved changes are not included" : folder,
    };

    private bool CanMove(int delta)
    {
        if (SelectedFile == null)
            return false;
        var target = Files.IndexOf(SelectedFile) + delta;
        return target >= 0 && target < Files.Count;
    }

    private void Move(int delta)
    {
        if (!CanMove(delta))
            return;
        var file = SelectedFile!;
        var index = Files.IndexOf(file);
        Files.Move(index, index + delta);
        SelectedFile = file;
    }

    private void Remove()
    {
        if (SelectedFile == null)
            return;
        var index = Files.IndexOf(SelectedFile);
        Files.RemoveAt(index);
        SelectedFile = Files.Count == 0 ? null : Files[Math.Min(index, Files.Count - 1)];
    }

    private void RaiseListChanged()
    {
        this.RaisePropertyChanged(nameof(CanCombine));
        this.RaisePropertyChanged(nameof(Summary));
        this.RaisePropertyChanged(nameof(CanAddOpenDocument));
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
}
