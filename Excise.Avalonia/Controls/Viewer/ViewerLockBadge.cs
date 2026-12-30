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
using Excise.Core.Localization;
using Excise.Objects.Primitives;

namespace Excise.Avalonia.Controls;

/// <summary>Viewer job moved off <see cref="PdfViewerControl"/> (#2814).</summary>
internal sealed class ViewerLockBadge
{
    private readonly PdfViewerControl _viewer;
    internal ViewerLockBadge(PdfViewerControl viewer) => _viewer = viewer;


    // The app's lock (Icons.axaml IconLock), and the same lock with its shackle lifted. Parsed on
    // first use: parsing needs the render platform, which a viewer built without one lacks.
    internal static Geometry ClosedLockGeometry => _closedLock ??= Geometry.Parse(ClosedLockPath);


    internal static Geometry OpenLockGeometry => _openLock ??= Geometry.Parse(OpenLockPath);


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


    /// <summary>Show the lock badge on the hovered annotation. Off by default; the app turns it on.</summary>
    internal bool ShowAnnotationLockBadge
    {
        get => _viewer.ShowAnnotationLockBadge;
        set => _viewer.ShowAnnotationLockBadge = value;
    }


    /// <summary>Runs when the lock badge is clicked, with <see cref="AnnotationLockToggleRequestedEventArgs"/> as its parameter.</summary>
    internal ICommand? AnnotationLockToggleRequestedCommand
    {
        get => _viewer.AnnotationLockToggleRequestedCommand;
        set => _viewer.AnnotationLockToggleRequestedCommand = value;
    }


    private PdfAnnotation? _lockBadgeAnnotation;

    private int _lockBadgePage;


    /// <summary>The annotation the badge is on, or null when it is hidden. For tests.</summary>
    internal PdfAnnotation? LockBadgeAnnotation => _viewer.LockBadge.IsVisible ? _lockBadgeAnnotation : null;


    /// <summary>Whether the badge shows the closed lock. For tests.</summary>
    internal bool LockBadgeShowsLocked => ReferenceEquals(_viewer.LockBadgeIcon.Data, ClosedLockGeometry);


    internal void WireLockBadge()
    {
        // A command, like every button the app shows (the command-binding sweep), so the
        // badge also works through automation's Invoke.
        _viewer.LockBadge.Command = new LockBadgeCommand(_viewer);
        _viewer.AnnotationLockToggleRequested += (_, e) => PdfViewerControl.ExecuteEventCommand(AnnotationLockToggleRequestedCommand, e);
    }


    internal bool IsLockBadgeEvent(PointerEventArgs e) =>
        e.Source is Visual source && (ReferenceEquals(source, _viewer.LockBadge) || _viewer.LockBadge.IsVisualAncestorOf(source));


    /// <summary>Called on every pointer move outside a drag: put the badge on the annotation under the pointer.</summary>
    internal void UpdateLockBadge(PointerEventArgs e)
    {
        if (_viewer.LockBadge.IsPointerOver || IsLockBadgeEvent(e))
            return;
        if (!ShowAnnotationLockBadge || _viewer.Document == null ||
            _viewer.InteractionMode is not (InteractionMode.None or InteractionMode.TextSelection))
        {
            HideLockBadge();
            return;
        }

        var annotation = _viewer.HitTestAnnotationForContextMenu(e);
        if (annotation == null || !_viewer.TryMapPointerToContent(e, out var pageNumber, out _, out _))
        {
            HideLockBadge();
            return;
        }

        ShowLockBadge(annotation, pageNumber);
    }


    internal void ShowLockBadge(PdfAnnotation annotation, int pageNumber)
    {
        var doc = _viewer.Document;
        if (doc == null || pageNumber < 1 || pageNumber > doc.PageCount)
            return;
        var box = annotation.DisplayBox(_viewer.ShownPage(doc, pageNumber).Rotation, _viewer.ZoomLevel);
        if (_viewer.GetViewerPositionForPageRect(pageNumber, box) is not { } rect)
        {
            HideLockBadge();
            return;
        }

        _lockBadgeAnnotation = annotation;
        _lockBadgePage = pageNumber;
        UpdateLockBadgeIcon();
        // Centred on the top-right corner, so the pointer reaches it without leaving the annotation.
        Canvas.SetLeft(_viewer.LockBadge, rect.Right - _viewer.LockBadge.Width / 2);
        Canvas.SetTop(_viewer.LockBadge, rect.Top - _viewer.LockBadge.Height / 2);
        _viewer.LockBadge.IsVisible = true;
    }


    internal void UpdateLockBadgeIcon()
    {
        var locked = _lockBadgeAnnotation is { } a && (a.IsLocked || a.IsContentsLocked);
        _viewer.LockBadgeIcon.Data = locked ? ClosedLockGeometry : OpenLockGeometry;
        var label = locked ? Messages.LockedClickToUnlock : Messages.ClickToLock;
        ToolTip.SetTip(_viewer.LockBadge, label);
        AutomationProperties.SetName(_viewer.LockBadge, locked ? Messages.UnlockAnnotation2 : Messages.LockAnnotation2);
    }


    internal void HideLockBadge()
    {
        if (_viewer.LockBadge is not { IsVisible: true }) return;
        _viewer.LockBadge.IsVisible = false;
        _lockBadgeAnnotation = null;
    }


    internal void OnLockBadgeClicked()
    {
        if (_lockBadgeAnnotation is not { } annotation)
            return;
        _viewer.RaiseAnnotationLockToggleRequested( new AnnotationLockToggleRequestedEventArgs(_lockBadgePage, annotation));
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
