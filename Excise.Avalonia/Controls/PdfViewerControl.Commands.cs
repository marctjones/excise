using System.Windows.Input;
using Avalonia;

namespace Excise.Avalonia.Controls;

/// <summary>
/// One <see cref="ICommand"/> property per viewer event, so a host binds the
/// control in XAML instead of forwarding events from code-behind (#2431). Each
/// command runs when its event is raised, with the event's arguments as its parameter,
/// when <see cref="ICommand.CanExecute"/> allows it. The events stay for hosts
/// that are not MVVM. Page changes have no command: bind
/// <see cref="CurrentPage"/> instead.
/// </summary>
public partial class PdfViewerControl
{
    public static readonly StyledProperty<ICommand?> RedactionDrawnCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(RedactionDrawnCommand));

    /// <summary>Runs when a redaction rectangle is drawn, with <see cref="RedactionDrawnEventArgs"/> as its parameter.</summary>
    public ICommand? RedactionDrawnCommand
    {
        get => GetValue(RedactionDrawnCommandProperty);
        set => SetValue(RedactionDrawnCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> TextSelectedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(TextSelectedCommand));

    /// <summary>Runs when text is selected, with <see cref="TextSelectedEventArgs"/> as its parameter.</summary>
    public ICommand? TextSelectedCommand
    {
        get => GetValue(TextSelectedCommandProperty);
        set => SetValue(TextSelectedCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> LinkClickedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(LinkClickedCommand));

    /// <summary>Runs when an internal-document link is clicked, with <see cref="LinkClickedEventArgs"/> as its parameter.</summary>
    public ICommand? LinkClickedCommand
    {
        get => GetValue(LinkClickedCommandProperty);
        set => SetValue(LinkClickedCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> ExternalLinkClickedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(ExternalLinkClickedCommand));

    /// <summary>Runs when an external (http/https/mailto) link is clicked; the command confirms before navigating, with <see cref="ExternalLinkClickedEventArgs"/> as its parameter.</summary>
    public ICommand? ExternalLinkClickedCommand
    {
        get => GetValue(ExternalLinkClickedCommandProperty);
        set => SetValue(ExternalLinkClickedCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> DangerousLinkClickedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(DangerousLinkClickedCommand));

    /// <summary>Runs when a link excise refuses to run is clicked, with <see cref="DangerousLinkClickedEventArgs"/> as its parameter.</summary>
    public ICommand? DangerousLinkClickedCommand
    {
        get => GetValue(DangerousLinkClickedCommandProperty);
        set => SetValue(DangerousLinkClickedCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> LinkHoveredCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(LinkHoveredCommand));

    /// <summary>Runs when the pointer moves onto or off a link, with <see cref="LinkHoveredEventArgs"/> as its parameter.</summary>
    public ICommand? LinkHoveredCommand
    {
        get => GetValue(LinkHoveredCommandProperty);
        set => SetValue(LinkHoveredCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> AnnotationHoveredCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(AnnotationHoveredCommand));

    /// <summary>Runs when the pointer moves onto or off an annotation with a description, with <see cref="AnnotationHoveredEventArgs"/> as its parameter.</summary>
    public ICommand? AnnotationHoveredCommand
    {
        get => GetValue(AnnotationHoveredCommandProperty);
        set => SetValue(AnnotationHoveredCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> StickyNoteClickedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(StickyNoteClickedCommand));

    /// <summary>Runs when an existing sticky note's icon is clicked, with <see cref="StickyNoteClickedEventArgs"/> as its parameter.</summary>
    public ICommand? StickyNoteClickedCommand
    {
        get => GetValue(StickyNoteClickedCommandProperty);
        set => SetValue(StickyNoteClickedCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> StickyNoteHoveredCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(StickyNoteHoveredCommand));

    /// <summary>Runs when the pointer moves onto or off a note's icon, with <see cref="StickyNoteHoveredEventArgs"/> as its parameter.</summary>
    public ICommand? StickyNoteHoveredCommand
    {
        get => GetValue(StickyNoteHoveredCommandProperty);
        set => SetValue(StickyNoteHoveredCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> StickyNotePlacementRequestedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(StickyNotePlacementRequestedCommand));

    /// <summary>Runs when the sticky-note tool places a note, with <see cref="StickyNotePlacementRequestedEventArgs"/> as its parameter.</summary>
    public ICommand? StickyNotePlacementRequestedCommand
    {
        get => GetValue(StickyNotePlacementRequestedCommandProperty);
        set => SetValue(StickyNotePlacementRequestedCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> StickyNoteMovedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(StickyNoteMovedCommand));

    /// <summary>Runs when an existing sticky note is dragged to a new place, with <see cref="StickyNoteMovedEventArgs"/> as its parameter.</summary>
    public ICommand? StickyNoteMovedCommand
    {
        get => GetValue(StickyNoteMovedCommandProperty);
        set => SetValue(StickyNoteMovedCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> FormFieldEditedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(FormFieldEditedCommand));

    /// <summary>Runs when a form field accepted an edit, with <see cref="FormFieldEditedEventArgs"/> as its parameter.</summary>
    public ICommand? FormFieldEditedCommand
    {
        get => GetValue(FormFieldEditedCommandProperty);
        set => SetValue(FormFieldEditedCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> FormFieldEditRejectedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(FormFieldEditRejectedCommand));

    /// <summary>Runs when a form field refused an edit, with <see cref="FormFieldEditRejectedEventArgs"/> as its parameter.</summary>
    public ICommand? FormFieldEditRejectedCommand
    {
        get => GetValue(FormFieldEditRejectedCommandProperty);
        set => SetValue(FormFieldEditRejectedCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> FormFieldRectDrawnCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(FormFieldRectDrawnCommand));

    /// <summary>Runs when a new form-field rectangle is drawn, with <see cref="FormFieldRectDrawnEventArgs"/> as its parameter.</summary>
    public ICommand? FormFieldRectDrawnCommand
    {
        get => GetValue(FormFieldRectDrawnCommandProperty);
        set => SetValue(FormFieldRectDrawnCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> ShapeAnnotationRectDrawnCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(ShapeAnnotationRectDrawnCommand));

    /// <summary>Runs when a shape-annotation rectangle is drawn, with <see cref="ShapeAnnotationRectDrawnEventArgs"/> as its parameter.</summary>
    public ICommand? ShapeAnnotationRectDrawnCommand
    {
        get => GetValue(ShapeAnnotationRectDrawnCommandProperty);
        set => SetValue(ShapeAnnotationRectDrawnCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> CropRectDrawnCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(CropRectDrawnCommand));

    /// <summary>Runs when a crop rectangle is drawn, with <see cref="CropRectDrawnEventArgs"/> as its parameter.</summary>
    public ICommand? CropRectDrawnCommand
    {
        get => GetValue(CropRectDrawnCommandProperty);
        set => SetValue(CropRectDrawnCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> AnnotationPathDrawnCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(AnnotationPathDrawnCommand));

    /// <summary>Runs when a free-form annotation stroke is finished, with <see cref="AnnotationPathDrawnEventArgs"/> as its parameter.</summary>
    public ICommand? AnnotationPathDrawnCommand
    {
        get => GetValue(AnnotationPathDrawnCommandProperty);
        set => SetValue(AnnotationPathDrawnCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> TypewriterTextCreatedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(TypewriterTextCreatedCommand));

    /// <summary>Runs when a typewriter box is created, with <see cref="TypewriterTextCreatedEventArgs"/> as its parameter.</summary>
    public ICommand? TypewriterTextCreatedCommand
    {
        get => GetValue(TypewriterTextCreatedCommandProperty);
        set => SetValue(TypewriterTextCreatedCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> TypewriterTextEditedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(TypewriterTextEditedCommand));

    /// <summary>Runs when a typewriter box's text changes, with <see cref="TypewriterTextEditedEventArgs"/> as its parameter.</summary>
    public ICommand? TypewriterTextEditedCommand
    {
        get => GetValue(TypewriterTextEditedCommandProperty);
        set => SetValue(TypewriterTextEditedCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> TypewriterTextBoundsChangedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(TypewriterTextBoundsChangedCommand));

    /// <summary>Runs when a typewriter box is moved or resized, with <see cref="TypewriterTextBoundsChangedEventArgs"/> as its parameter.</summary>
    public ICommand? TypewriterTextBoundsChangedCommand
    {
        get => GetValue(TypewriterTextBoundsChangedCommandProperty);
        set => SetValue(TypewriterTextBoundsChangedCommandProperty, value);
    }

    public static readonly StyledProperty<ICommand?> TypewriterTextDeletedCommandProperty =
        AvaloniaProperty.Register<PdfViewerControl, ICommand?>(nameof(TypewriterTextDeletedCommand));

    /// <summary>Runs when a typewriter box is deleted, with <see cref="TypewriterTextDeletedEventArgs"/> as its parameter.</summary>
    public ICommand? TypewriterTextDeletedCommand
    {
        get => GetValue(TypewriterTextDeletedCommandProperty);
        set => SetValue(TypewriterTextDeletedCommandProperty, value);
    }

    private void ForwardEventsToCommands()
    {
        RedactionDrawn += (_, e) => ExecuteEventCommand(RedactionDrawnCommand, e);
        TextSelected += (_, e) => ExecuteEventCommand(TextSelectedCommand, e);
        LinkClicked += (_, e) => ExecuteEventCommand(LinkClickedCommand, e);
        ExternalLinkClicked += (_, e) => ExecuteEventCommand(ExternalLinkClickedCommand, e);
        DangerousLinkClicked += (_, e) => ExecuteEventCommand(DangerousLinkClickedCommand, e);
        LinkHovered += (_, e) => ExecuteEventCommand(LinkHoveredCommand, e);
        AnnotationHovered += (_, e) => ExecuteEventCommand(AnnotationHoveredCommand, e);
        StickyNoteClicked += (_, e) => ExecuteEventCommand(StickyNoteClickedCommand, e);
        StickyNoteHovered += (_, e) => ExecuteEventCommand(StickyNoteHoveredCommand, e);
        StickyNotePlacementRequested += (_, e) => ExecuteEventCommand(StickyNotePlacementRequestedCommand, e);
        StickyNoteMoved += (_, e) => ExecuteEventCommand(StickyNoteMovedCommand, e);
        AnnotationMoved += (_, e) => ExecuteEventCommand(AnnotationMovedCommand, e);
        FormFieldEdited += (_, e) => ExecuteEventCommand(FormFieldEditedCommand, e);
        FormFieldEditRejected += (_, e) => ExecuteEventCommand(FormFieldEditRejectedCommand, e);
        FormFieldRectDrawn += (_, e) => ExecuteEventCommand(FormFieldRectDrawnCommand, e);
        ShapeAnnotationRectDrawn += (_, e) => ExecuteEventCommand(ShapeAnnotationRectDrawnCommand, e);
        CropRectDrawn += (_, e) => ExecuteEventCommand(CropRectDrawnCommand, e);
        AnnotationPathDrawn += (_, e) => ExecuteEventCommand(AnnotationPathDrawnCommand, e);
        TypewriterTextCreated += (_, e) => ExecuteEventCommand(TypewriterTextCreatedCommand, e);
        TypewriterTextEdited += (_, e) => ExecuteEventCommand(TypewriterTextEditedCommand, e);
        TypewriterTextBoundsChanged += (_, e) => ExecuteEventCommand(TypewriterTextBoundsChangedCommand, e);
        TypewriterTextDeleted += (_, e) => ExecuteEventCommand(TypewriterTextDeletedCommand, e);
    }

    internal static void ExecuteEventCommand(ICommand? command, object parameter)
    {
        if (command?.CanExecute(parameter) == true)
            command.Execute(parameter);
    }
}
