using System;
using System.Collections.Generic;
using System.ComponentModel;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The text selected on the page. It lives on <see cref="PageTextSelection"/>, which the views bind to directly.
/// </summary>
internal partial class MainWindowViewModel
{
    public PageTextSelection TextSelection { get; } = new();

    private void OnTextSelectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PageTextSelection.IsCopyable))
            this.RaisePropertyChanged(nameof(CanCopyText));
    }
}
