using Excise.Core.Document;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>What the page's right-click menu was opened on. The viewer supplies it.</summary>
internal sealed class ContextMenuTarget : ViewModelBase
{
    private PdfAnnotation? _annotation;

    /// <summary>1-based page the menu was opened on, 0 when none.</summary>
    public int PageNumber { get; set; }

    /// <summary>Where on the page it was opened, in PDF points; the viewer sets it.</summary>
    public global::Avalonia.Point? PagePoint { get; set; }

    /// <summary>The annotation that was right-clicked, or null (#1815).</summary>
    public PdfAnnotation? Annotation
    {
        get => _annotation;
        set
        {
            if (!ReferenceEquals(_annotation, value))
                this.RaiseAndSetIfChanged(ref _annotation, value);
        }
    }
}
