using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// A dialog view model that marks the field a refused entry is wrong in (#2475). It implements
/// <see cref="INotifyDataErrorInfo"/>, so Avalonia draws the error on the bound control
/// (<c>DataValidationErrors</c>) and reports it through automation with that field, instead of
/// one footer line a screen reader does not tie to anything. Validation still runs on confirm,
/// not per keystroke; editing a field clears its own error.
/// </summary>
internal abstract class FieldValidatingViewModel : ReactiveObject, INotifyDataErrorInfo
{
    private readonly Dictionary<string, string> _fieldErrors = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;

    /// <inheritdoc />
    public bool HasErrors => _fieldErrors.Count > 0;

    /// <inheritdoc />
    public IEnumerable GetErrors(string? propertyName) =>
        propertyName != null && _fieldErrors.TryGetValue(propertyName, out var error)
            ? new[] { error }
            : Array.Empty<string>();

    /// <summary>The error shown on <paramref name="propertyName"/>, or null.</summary>
    internal string? FieldError(string propertyName) =>
        _fieldErrors.TryGetValue(propertyName, out var error) ? error : null;

    /// <summary>Marks <paramref name="propertyName"/> wrong with <paramref name="error"/>, or clears it when null.</summary>
    protected void SetFieldError(string propertyName, string? error)
    {
        bool changed = error == null
            ? _fieldErrors.Remove(propertyName)
            : !_fieldErrors.TryGetValue(propertyName, out var current) || current != error;
        if (error != null)
            _fieldErrors[propertyName] = error;
        if (!changed)
            return;
        ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(propertyName));
        this.RaisePropertyChanged(nameof(HasErrors));
        OnFieldErrorsChanged();
    }

    /// <summary>Called after any field's error is set or cleared.</summary>
    protected virtual void OnFieldErrorsChanged()
    {
    }

    /// <summary>Clears every field's error, before a fresh validation pass.</summary>
    protected void ClearFieldErrors()
    {
        foreach (var name in new List<string>(_fieldErrors.Keys))
            SetFieldError(name, null);
    }
}
