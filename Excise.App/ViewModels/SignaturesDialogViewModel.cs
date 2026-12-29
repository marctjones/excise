using Avalonia.Media;
using Excise.App.Services;
using ReactiveUI;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;

namespace Excise.App.ViewModels;

/// <summary>One row of the Signatures window.</summary>
internal sealed class SavedSignatureItem : ReactiveObject
{
    private readonly SignaturesDialogViewModel _owner;

    internal SavedSignatureItem(StoredSignature stored, IImage? preview, SignaturesDialogViewModel owner)
    {
        _owner = owner;
        Id = stored.Id;
        IsInitials = stored.IsInitials;
        Preview = preview;
        _name = stored.Name;
        _isUsual = stored.IsUsual;
        PlaceCommand = ReactiveCommand.Create(() => _owner.Place(Id));
        MakeUsualCommand = ReactiveCommand.Create(() => _owner.MakeUsual(this));
        AskDeleteCommand = ReactiveCommand.Create(() => { IsConfirmingDelete = true; });
        KeepCommand = ReactiveCommand.Create(() => { IsConfirmingDelete = false; });
        DeleteCommand = ReactiveCommand.Create(() => _owner.Delete(this));
    }

    public Guid Id { get; }
    public bool IsInitials { get; }
    public IImage? Preview { get; }

    private string _name;

    /// <summary>Saved as soon as it is changed; an empty name is not taken.</summary>
    public string Name
    {
        get => _name;
        set
        {
            var name = value?.Trim() ?? string.Empty;
            if (name.Length > 0 && name != _name && _owner.Rename(this, name))
                _name = name;
            this.RaisePropertyChanged();
        }
    }

    private bool _isUsual;

    /// <summary>The one the menu's Place command uses.</summary>
    public bool IsUsual
    {
        get => _isUsual;
        internal set
        {
            this.RaiseAndSetIfChanged(ref _isUsual, value);
            this.RaisePropertyChanged(nameof(KindText));
        }
    }

    public string KindText => (IsInitials, IsUsual) switch
    {
        (true, true) => Strings.InitialsTheUsualOne,
        (true, false) => Strings.Initials,
        (false, true) => Strings.SignatureTheUsualOne,
        _ => Strings.Signature,
    };

    private bool _isConfirmingDelete;

    /// <summary>Delete was pressed once: the row asks before the picture is gone.</summary>
    public bool IsConfirmingDelete
    {
        get => _isConfirmingDelete;
        private set => this.RaiseAndSetIfChanged(ref _isConfirmingDelete, value);
    }

    public ReactiveCommand<Unit, Unit> PlaceCommand { get; }
    public ReactiveCommand<Unit, Unit> MakeUsualCommand { get; }
    public ReactiveCommand<Unit, Unit> AskDeleteCommand { get; }
    public ReactiveCommand<Unit, Unit> KeepCommand { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand { get; }
}

/// <summary>
/// The Signatures window (#2587): the saved signatures and initials, to place, rename, delete, choose
/// the usual one or add another. Placing and adding happen after it closes, through
/// <see cref="ToPlace"/> and <see cref="ToAdd"/>.
/// </summary>
internal sealed class SignaturesDialogViewModel : ReactiveObject
{
    private readonly SignatureStore _store;

    public SignaturesDialogViewModel(SignatureStore store, bool canPlace)
    {
        _store = store;
        CanPlace = canPlace;
        foreach (var stored in store.List().OrderBy(s => s.IsInitials))
        {
            var picture = store.LoadPicture(stored.Id);
            Items.Add(new SavedSignatureItem(stored, picture == null ? null : SignaturePictures.ToPreview(picture), this));
        }
        AddSignatureCommand = ReactiveCommand.Create(() => Add(initials: false));
        AddInitialsCommand = ReactiveCommand.Create(() => Add(initials: true));
        CloseCommand = ReactiveCommand.Create(RequestClose);
    }

    public ObservableCollection<SavedSignatureItem> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;

    /// <summary>A document is open to place one in.</summary>
    public bool CanPlace { get; }

    /// <summary>Why the last change failed; null when it did not.</summary>
    public string? Problem { get; private set; }

    /// <summary>The saved signature to place now; null for none.</summary>
    public Guid? ToPlace { get; private set; }

    /// <summary>Whether to make new initials (true) or a new signature (false); null for neither.</summary>
    public bool? ToAdd { get; private set; }

    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> AddSignatureCommand { get; }
    public ReactiveCommand<Unit, Unit> AddInitialsCommand { get; }
    public ReactiveCommand<Unit, Unit> CloseCommand { get; }

    internal void Place(Guid id)
    {
        ToPlace = id;
        RequestClose();
    }

    private void Add(bool initials)
    {
        ToAdd = initials;
        RequestClose();
    }

    internal bool Rename(SavedSignatureItem item, string name) => Report(_store.Rename(item.Id, name));

    internal void MakeUsual(SavedSignatureItem item)
    {
        if (Report(_store.MakeUsual(item.Id)))
            ShowUsual();
    }

    internal void Delete(SavedSignatureItem item)
    {
        if (!Report(_store.Delete(item.Id)))
            return;
        Items.Remove(item);
        ShowUsual();
        this.RaisePropertyChanged(nameof(IsEmpty));
    }

    private void ShowUsual()
    {
        var usual = _store.List().Where(s => s.IsUsual).Select(s => s.Id).ToHashSet();
        foreach (var item in Items)
            item.IsUsual = usual.Contains(item.Id);
    }

    private bool Report(bool saved)
    {
        Problem = saved ? null : Strings.TheChangeCouldNotBeSaved;
        this.RaisePropertyChanged(nameof(Problem));
        return saved;
    }

    private void RequestClose() => CloseRequested?.Invoke(this, EventArgs.Empty);
}
