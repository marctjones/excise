using System;
using System.Collections.Generic;
using System.ComponentModel;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The text selected on the page. It lives on <see cref="PageTextSelection"/>; these members forward
/// under the names bindings and tests use.
/// </summary>
internal partial class MainWindowViewModel
{
    internal PageTextSelection TextSelection { get; } = new();

    /// <inheritdoc cref="PageTextSelection.PageArea"/>
    public PdfPageRect? CurrentTextSelectionPageArea
    {
        get => TextSelection.PageArea;
        set => TextSelection.PageArea = value;
    }

    /// <inheritdoc cref="PageTextSelection.LineRectangles"/>
    public IReadOnlyList<PdfRectangle> CurrentTextSelectionLineRectangles
    {
        get => TextSelection.LineRectangles;
        set => TextSelection.LineRectangles = value;
    }

    /// <inheritdoc cref="PageTextSelection.Text"/>
    public string SelectedText
    {
        get => TextSelection.Text;
        set => TextSelection.Text = value;
    }

    /// <inheritdoc cref="PageTextSelection.HasText"/>
    public bool HasTextSelection => TextSelection.HasText;

    /// <inheritdoc cref="PageTextSelection.IsCopyable"/>
    public bool HasCopyableSelection => TextSelection.IsCopyable;

    private void OnTextSelectionPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        this.RaisePropertyChanged(e.PropertyName switch
        {
            nameof(PageTextSelection.PageArea) => nameof(CurrentTextSelectionPageArea),
            nameof(PageTextSelection.Text) => nameof(SelectedText),
            nameof(PageTextSelection.HasText) => nameof(HasTextSelection),
            nameof(PageTextSelection.IsCopyable) => nameof(HasCopyableSelection),
            _ => e.PropertyName,
        });
}
