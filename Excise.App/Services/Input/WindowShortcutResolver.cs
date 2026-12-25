using Avalonia.Input;

namespace Excise.App.Services.Input;

// Matching only: commands, focus changes and event consumption stay in the view. See #1962.
internal readonly record struct WindowShortcutContext(
    bool SearchVisible, bool RedactionMode, bool CanCopyText, bool TextBoxFocused, bool ComboBoxFocused,
    bool AnnotationToolArmed = false, bool FullScreen = false,
    bool AnnotationSelected = false);

internal enum WindowShortcut
{
    None,
    ToggleOutline,
    ToggleThumbnails,
    OpenFile,
    SaveFile,
    SaveAs,
    CloseDocument,
    Print,
    ShowPreferences,
    ShowShortcuts,
    ShowDocumentation,
    UseSelectionForFind,
    Quit,
    ToggleSearch,
    FocusPageBox,
    BookmarkPage,
    GoBack,
    GoForward,
    FindNext,
    FindPrevious,
    CloseSearch,
    DisarmAnnotationTool,
    ToggleFullScreen,
    ApplyRedaction,
    RotatePageLeft,
    RotateViewLeft,
    RotateViewRight,
    ToggleRedactionMode,
    RotatePageRight,
    ZoomActualSize,
    ZoomFitWidth,
    ZoomFitPage,
    ZoomIn,
    ZoomOut,
    ToggleTextSelectionMode,
    NextPage,
    PreviousPage,
    FirstPage,
    LastPage,
    Undo,
    Redo,
    SelectAllText,
    ToggleContinuousView,
    CopyText,
    Cut,
    Paste,
    DeleteAnnotation,
    OpenInNewTab,
    // The focus is the window's, so MainWindow runs these two itself (#2465).
    NextArea,
    PreviousArea
}

internal static class WindowShortcutResolver
{
    private const KeyModifiers Control = KeyModifiers.Control;
    private const KeyModifiers Shift = KeyModifiers.Shift;
    private const KeyModifiers Unmodified = Control | Shift | KeyModifiers.Alt | KeyModifiers.Meta;

    // Ordered legacy precedence. Required/forbidden masks intentionally allow extra modifiers:
    // e.g. Ctrl+Shift+O toggles the outline (#369). Ctrl+Alt+O (⌥⌘O) no longer opens a file: it is
    // AltGr+O on Windows layouts that type a letter with it, and ⌥⌘O is a different chord on macOS (#2524).
    // Bare R/T no longer change mode: letters belong to text input (#1976, #1977).
    // This is not a replacement for menu InputGesture/interaction-registry authority.
    private static readonly Binding[] Bindings =
    [
        new(Key.O, Control | Shift, 0, WindowShortcut.ToggleOutline),
        new(Key.T, Control | Shift, 0, WindowShortcut.ToggleThumbnails),
        new(Key.O, Control, KeyModifiers.Alt, WindowShortcut.OpenFile),
        // #2457: the browsers' new-tab key; Ctrl+Shift+T above is Thumbnails.
        new(Key.T, Control, Shift | KeyModifiers.Alt, WindowShortcut.OpenInNewTab),
        new(Key.S, Control, Shift, WindowShortcut.SaveFile),
        new(Key.S, Control | Shift, 0, WindowShortcut.SaveAs),
        new(Key.W, Control, 0, WindowShortcut.CloseDocument),
        new(Key.P, Control, 0, WindowShortcut.Print),
        // #2456: Ctrl+E (⌘E) is Use Selection for Find, as on macOS; Export Current Page has no key.
        new(Key.E, Control, 0, WindowShortcut.UseSelectionForFind),
        new(Key.OemComma, Control, 0, WindowShortcut.ShowPreferences),
        // #2456: F1 is Help; Ctrl+/ lists the shortcuts, and Ctrl+? (GNOME's key) does too.
        new(Key.F1, 0, 0, WindowShortcut.ShowDocumentation),
        // #2465: the Windows and GNOME key for moving between a window's areas.
        new(Key.F6, 0, Unmodified, WindowShortcut.NextArea),
        new(Key.F6, Shift, Control | KeyModifiers.Alt | KeyModifiers.Meta, WindowShortcut.PreviousArea),
        new(Key.F11, 0, Unmodified, WindowShortcut.ToggleFullScreen),
        new(Key.OemQuestion, Control, KeyModifiers.Alt, WindowShortcut.ShowShortcuts),
        new(Key.Q, Control, Shift | KeyModifiers.Alt, WindowShortcut.Quit),
        new(Key.F, Control, 0, WindowShortcut.ToggleSearch),
        // #2315: Go to Page. On macOS Cmd+G is Find Next, so there it is Cmd+Option+G, as in Preview.
        new(Key.G, Control, Shift, WindowShortcut.FocusPageBox),
        // #2379: the browsers' key, and Preview's on macOS.
        new(Key.D, Control, Shift | KeyModifiers.Alt, WindowShortcut.BookmarkPage),
        // #2314: Alt+Left/Right as in browsers and readers; Cmd+[ and Cmd+] on macOS.
        new(Key.Left, KeyModifiers.Alt, Control | Shift | KeyModifiers.Meta, WindowShortcut.GoBack, Guard.NotTextInput),
        new(Key.Right, KeyModifiers.Alt, Control | Shift | KeyModifiers.Meta, WindowShortcut.GoForward, Guard.NotTextInput),
        new(Key.OemOpenBrackets, Control, Shift | KeyModifiers.Alt, WindowShortcut.GoBack, Guard.NotTextInput),
        new(Key.OemCloseBrackets, Control, Shift | KeyModifiers.Alt, WindowShortcut.GoForward, Guard.NotTextInput),
        new(Key.F3, 0, Shift, WindowShortcut.FindNext),
        new(Key.F3, Shift, 0, WindowShortcut.FindPrevious),
        new(Key.Escape, 0, 0, WindowShortcut.CloseSearch, Guard.SearchVisible),
        new(Key.Enter, 0, Unmodified, WindowShortcut.ApplyRedaction, Guard.ApplyRedaction),
        new(Key.Return, 0, Unmodified, WindowShortcut.ApplyRedaction, Guard.ApplyRedaction),
        // #2324: with Shift only the view turns, not the page in the file.
        new(Key.L, Control | Shift, 0, WindowShortcut.RotateViewLeft),
        new(Key.R, Control | Shift, 0, WindowShortcut.RotateViewRight),
        new(Key.L, Control, 0, WindowShortcut.RotatePageLeft),
        new(Key.R, Control, 0, WindowShortcut.RotatePageRight),
        // #2458: Acrobat Reader's and SumatraPDF's zoom keys. macOS maps its own in Resolve.
        new(Key.D0, Control, 0, WindowShortcut.ZoomFitPage),
        new(Key.D1, Control, 0, WindowShortcut.ZoomActualSize),
        new(Key.D2, Control, 0, WindowShortcut.ZoomFitWidth),
        new(Key.OemPlus, Control, 0, WindowShortcut.ZoomIn),
        new(Key.Add, Control, 0, WindowShortcut.ZoomIn),
        new(Key.OemMinus, Control, 0, WindowShortcut.ZoomOut),
        new(Key.Subtract, Control, 0, WindowShortcut.ZoomOut),
        new(Key.PageDown, 0, 0, WindowShortcut.NextPage, Guard.NotTextInput),
        new(Key.Down, 0, Control, WindowShortcut.NextPage, Guard.NotTextInput),
        new(Key.PageUp, 0, 0, WindowShortcut.PreviousPage, Guard.NotTextInput),
        // #2326: Space and Shift+Space page as in every other reader. A focused button or
        // text box handles Space first, so this never steals it from a control.
        new(Key.Space, Shift, Control | KeyModifiers.Alt | KeyModifiers.Meta, WindowShortcut.PreviousPage, Guard.NotTextInput),
        new(Key.Space, 0, Unmodified, WindowShortcut.NextPage, Guard.NotTextInput),
        new(Key.Up, 0, Control, WindowShortcut.PreviousPage, Guard.NotTextInput),
        // #2316: with only the page on screen the arrows turn it, as in every presentation.
        new(Key.Right, 0, Unmodified, WindowShortcut.NextPage, Guard.FullScreen),
        new(Key.Left, 0, Unmodified, WindowShortcut.PreviousPage, Guard.FullScreen),
        new(Key.Home, 0, 0, WindowShortcut.FirstPage, Guard.NotTextInput),
        new(Key.End, 0, 0, WindowShortcut.LastPage, Guard.NotTextInput),
        new(Key.Z, Control, Shift, WindowShortcut.Undo, Guard.NotTextInput),
        new(Key.Y, Control, 0, WindowShortcut.Redo, Guard.NotTextInput),
        new(Key.A, Control, Shift, WindowShortcut.SelectAllText, Guard.NotTextInput),
        new(Key.C, Control | Shift, 0, WindowShortcut.ToggleContinuousView, Guard.NotTextInput),
        new(Key.C, Control, Shift, WindowShortcut.CopyText, Guard.CopyText),
        // #2643: a focused text box has already handled these; here they are for what is on the page.
        new(Key.X, Control, Shift | KeyModifiers.Alt, WindowShortcut.Cut, Guard.AnnotationSelected),
        new(Key.V, Control, Shift | KeyModifiers.Alt, WindowShortcut.Paste, Guard.NotTextInput),
        new(Key.Delete, 0, Unmodified, WindowShortcut.DeleteAnnotation, Guard.AnnotationSelected),
        new(Key.Back, 0, Unmodified, WindowShortcut.DeleteAnnotation, Guard.AnnotationSelected)
    ];

    internal static WindowShortcut Resolve(Key key, KeyModifiers modifiers, WindowShortcutContext context, bool mac = false)
    {
        if (mac)
        {
            if ((modifiers & KeyModifiers.Meta) != 0)
            {
                // Cmd is primary. Ctrl remains a document-focus compatibility alias;
                // inside editors its native cursor/editing commands must pass through (#1977).
                // #2316: macOS's own full-screen key, before ⌘F claims it.
                if (key == Key.F && (modifiers & (Control | Shift | KeyModifiers.Alt)) == Control)
                    return WindowShortcut.ToggleFullScreen;
                modifiers = (modifiers & ~KeyModifiers.Meta) | Control;
                if (key == Key.G && (modifiers & KeyModifiers.Alt) != 0)
                    return WindowShortcut.FocusPageBox;
                if (key == Key.G)
                    return (modifiers & Shift) != 0 ? WindowShortcut.FindPrevious : WindowShortcut.FindNext;
                if (key == Key.Z && (modifiers & Shift) != 0)
                    return context.TextBoxFocused || context.ComboBoxFocused ? WindowShortcut.None : WindowShortcut.Redo;
            }
            else if ((modifiers & Control) != 0 && (context.TextBoxFocused || context.ComboBoxFocused))
                return WindowShortcut.None;

            // #2456: Quit is the application menu's ⌘Q, which AppKit handles itself.
            if (key == Key.Q)
                return WindowShortcut.None;
            // #2458: Preview's zoom keys, ⌘0 Actual Size and ⌘9 Zoom to Fit, plus ⌘1 Fit Width.
            if ((modifiers & Control) != 0)
            {
                switch (key)
                {
                    case Key.D0: return WindowShortcut.ZoomActualSize;
                    case Key.D1: return WindowShortcut.ZoomFitWidth;
                    case Key.D9: return WindowShortcut.ZoomFitPage;
                    case Key.D2: return WindowShortcut.None;
                }
            }
        }
        // #2494: Escape puts down an armed annotation tool once the search bar is closed.
        if (key == Key.Escape && modifiers == 0 && !context.SearchVisible && context.AnnotationToolArmed &&
            !context.TextBoxFocused && !context.ComboBoxFocused)
            return WindowShortcut.DisarmAnnotationTool;
        // #2316: with nothing else for it to close, Escape leaves full screen.
        if (key == Key.Escape && modifiers == 0 && !context.SearchVisible && context.FullScreen &&
            !context.TextBoxFocused && !context.ComboBoxFocused)
            return WindowShortcut.ToggleFullScreen;
        foreach (var binding in Bindings)
        {
            if (binding.Key == key && (modifiers & binding.Required) == binding.Required &&
                (modifiers & binding.Forbidden) == 0)
                return Allows(binding.Condition, context) ? binding.Action : WindowShortcut.None;
        }
        return WindowShortcut.None;
    }

    private static bool Allows(Guard guard, WindowShortcutContext context) => guard switch
    {
        Guard.SearchVisible => context.SearchVisible,
        Guard.ApplyRedaction => context.RedactionMode && !context.TextBoxFocused && !context.ComboBoxFocused,
        Guard.NotTextInput => !context.TextBoxFocused && !context.ComboBoxFocused,
        Guard.FullScreen => context.FullScreen && !context.TextBoxFocused && !context.ComboBoxFocused,
        Guard.AnnotationSelected => context.AnnotationSelected && !context.TextBoxFocused && !context.ComboBoxFocused,
        Guard.CopyText => context.CanCopyText && !context.TextBoxFocused && !context.ComboBoxFocused,
        _ => true
    };

    private enum Guard { Always, SearchVisible, ApplyRedaction, NotTextInput, FullScreen, CopyText, AnnotationSelected }
    private readonly record struct Binding(Key Key, KeyModifiers Required, KeyModifiers Forbidden,
        WindowShortcut Action, Guard Condition = Guard.Always);
}
