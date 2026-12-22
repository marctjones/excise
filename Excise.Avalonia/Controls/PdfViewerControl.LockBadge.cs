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
    // The app's lock (Icons.axaml IconLock), and the same lock with its shackle lifted. Parsed on
    // first use: parsing needs the render platform, which a viewer built without one lacks.
    private static Geometry ClosedLockGeometry => _closedLock ??= Geometry.Parse(ClosedLockPath);

    private static Geometry OpenLockGeometry => _openLock ??= Geometry.Parse(OpenLockPath);

    private static Geometry? _closedLock;
    private static Geometry? _openLock;

    private const string ClosedLockPath =
        "F1 M16.75,10.25 L19.75,10.25 L19.75,21.75 L4.25,21.75 L4.25,10.25 L7.25,10.25 L7.25,7 Q7.25,5.032 8.641,3.641 " +
        "Q10.032,2.25 12,2.25 Q13.968,2.25 15.359,3.641 Q16.75,5.032 16.75,7 L16.75,10.25 Z " +
        "M7.25,11.75 L5.75,11.75 L5.75,20.25 L18.25,20.25 L18.25,11.75 L7.25,11.75 Z " +
        "M8.75,10.25 L15.25,10.25 L15.25,7 Q15.25,3.75 12,3.75 Q8.75,3.75 8.75,7 L8.75,10.25 Z " +
        "M12.75,17.75 L11.25,17.75 L11.25,14.25 L12.75,14.25 L12.75,17.75 Z";

    private const string OpenLockPath =
        "F1 M4.25,10.25 L19.75,10.25 L19.75,21.75 L4.25,21.75 Z " +
        "M5.75,11.75 L5.75,20.25 L18.25,20.25 L18.25,11.75 Z " +
        "M7.25,10.25 L7.25,7 Q7.25,5.032 8.641,3.641 Q10.032,2.25 12,2.25 Q13.968,2.25 15.359,3.641 " +
        "Q16.75,5.032 16.75,7 L16.75,8 L15.25,8 L15.25,7 Q15.25,3.75 12,3.75 Q8.75,3.75 8.75,7 L8.75,10.25 Z " +
        "M12.75,17.75 L11.25,17.75 L11.25,14.25 L12.75,14.25 L12.75,17.75 Z";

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

    private PdfAnnotation? _lockBadgeAnnotation;
    private int _lockBadgePage;

    /// <summary>The annotation the badge is on, or null when it is hidden. For tests.</summary>
    internal PdfAnnotation? LockBadgeAnnotation => LockBadge.IsVisible ? _lockBadgeAnnotation : null;

    /// <summary>Whether the badge shows the closed lock. For tests.</summary>
    internal bool LockBadgeShowsLocked => ReferenceEquals(LockBadgeIcon.Data, ClosedLockGeometry);

    private void WireLockBadge()
    {
        // A command, like every button the app shows (the command-binding sweep), so the
        // badge also works through automation's Invoke.
        LockBadge.Command = new LockBadgeCommand(this);
        AnnotationLockToggleRequested += (_, e) => ExecuteEventCommand(AnnotationLockToggleRequestedCommand, e);
    }

    private bool IsLockBadgeEvent(PointerEventArgs e) =>
        e.Source is Visual source && (ReferenceEquals(source, LockBadge) || LockBadge.IsVisualAncestorOf(source));

    /// <summary>Called on every pointer move outside a drag: put the badge on the annotation under the pointer.</summary>
    private void UpdateLockBadge(PointerEventArgs e)
    {
        if (LockBadge.IsPointerOver || IsLockBadgeEvent(e))
            return;
        if (!ShowAnnotationLockBadge || Document == null ||
            InteractionMode is not (InteractionMode.None or InteractionMode.TextSelection))
        {
            HideLockBadge();
            return;
        }

        var annotation = HitTestAnnotationForContextMenu(e);
        if (annotation == null || !TryMapPointerToContent(e, out var pageNumber, out _, out _))
        {
            HideLockBadge();
            return;
        }

        ShowLockBadge(annotation, pageNumber);
    }

    internal void ShowLockBadge(PdfAnnotation annotation, int pageNumber)
    {
        var doc = Document;
        if (doc == null || pageNumber < 1 || pageNumber > doc.PageCount)
            return;
        var box = annotation.DisplayBox(ShownPage(doc, pageNumber).Rotation, ZoomLevel);
        if (GetViewerPositionForPageRect(pageNumber, box) is not { } rect)
        {
            HideLockBadge();
            return;
        }

        _lockBadgeAnnotation = annotation;
        _lockBadgePage = pageNumber;
        UpdateLockBadgeIcon();
        // Centred on the top-right corner, so the pointer reaches it without leaving the annotation.
        Canvas.SetLeft(LockBadge, rect.Right - LockBadge.Width / 2);
        Canvas.SetTop(LockBadge, rect.Top - LockBadge.Height / 2);
        LockBadge.IsVisible = true;
    }

    private void UpdateLockBadgeIcon()
    {
        var locked = _lockBadgeAnnotation is { } a && (a.IsLocked || a.IsContentsLocked);
        LockBadgeIcon.Data = locked ? ClosedLockGeometry : OpenLockGeometry;
        var label = locked ? "Locked. Click to unlock" : "Click to lock";
        ToolTip.SetTip(LockBadge, label);
        AutomationProperties.SetName(LockBadge, locked ? "Unlock annotation" : "Lock annotation");
    }

    internal void HideLockBadge()
    {
        if (LockBadge is not { IsVisible: true }) return;
        LockBadge.IsVisible = false;
        _lockBadgeAnnotation = null;
    }

    private void OnLockBadgeClicked()
    {
        if (_lockBadgeAnnotation is not { } annotation)
            return;
        AnnotationLockToggleRequested?.Invoke(this, new AnnotationLockToggleRequestedEventArgs(_lockBadgePage, annotation));
        // The host changes /F in place; show the new state once it has.
        Dispatcher.UIThread.Post(UpdateLockBadgeIcon);
    }

    private sealed class LockBadgeCommand(PdfViewerControl viewer) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => viewer.OnLockBadgeClicked();
    }
}
