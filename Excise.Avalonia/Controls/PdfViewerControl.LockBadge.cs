using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The lock badge (#2508): while the pointer is on an annotation, a small lock sits on its
/// top-right corner, closed when the annotation is Locked or LockedContents (§12.5.3) and open
/// when it is not. Clicking it raises <see cref="AnnotationLockToggleRequested"/>; the host
/// changes the flags. Shown only with <see cref="ShowAnnotationLockBadge"/> and the reading tool.
/// </summary>
public partial class PdfViewerControl
{


    public static readonly StyledProperty<bool> ShowAnnotationLockBadgeProperty =
        AvaloniaProperty.Register<PdfViewerControl, bool>(nameof(ShowAnnotationLockBadge));

    /// <summary>Show the lock badge on the hovered annotation. Off by default; the app turns it on.</summary>
    public bool ShowAnnotationLockBadge
    {
        get => GetValue(ShowAnnotationLockBadgeProperty);
        set => SetValue(ShowAnnotationLockBadgeProperty, value);
    }

    public static readonly StyledProperty<ICommand?> AnnotationLockToggleRequestedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(AnnotationLockToggleRequestedCommand));

    /// <summary>Runs when the lock badge is clicked, with <see cref="AnnotationLockToggleRequestedEventArgs"/> as its parameter.</summary>
    public ICommand? AnnotationLockToggleRequestedCommand
    {
        get => GetValue(AnnotationLockToggleRequestedCommandProperty);
        set => SetValue(AnnotationLockToggleRequestedCommandProperty, value);
    }


    /// <summary>The lock badge was clicked: lock the annotation if it is unlocked, unlock it if it is locked.</summary>
    public event EventHandler<AnnotationLockToggleRequestedEventArgs>? AnnotationLockToggleRequested;

    /// <summary>The annotation the badge is on, or null when it is hidden. For tests.</summary>
    internal PdfAnnotation? LockBadgeAnnotation => _lockBadgeOwner.LockBadgeAnnotation;


    /// <summary>Whether the badge shows the closed lock. For tests.</summary>
    internal bool LockBadgeShowsLocked => _lockBadgeOwner.LockBadgeShowsLocked;


    private void WireLockBadge() => _lockBadgeOwner.WireLockBadge();


    internal bool IsLockBadgeEvent(PointerEventArgs e) => _lockBadgeOwner.IsLockBadgeEvent(e);


    /// <summary>Called on every pointer move outside a drag: put the badge on the annotation under the pointer.</summary>
    internal void UpdateLockBadge(PointerEventArgs e) => _lockBadgeOwner.UpdateLockBadge(e);


    internal void ShowLockBadge(PdfAnnotation annotation, int pageNumber) => _lockBadgeOwner.ShowLockBadge(annotation, pageNumber);


    internal void HideLockBadge() => _lockBadgeOwner.HideLockBadge();

    internal void OnLockBadgeClicked() => _lockBadgeOwner.OnLockBadgeClicked();
}
