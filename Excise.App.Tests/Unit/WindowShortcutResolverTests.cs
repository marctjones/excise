using Avalonia.Input;
using Excise.App.Services.Input;

namespace Excise.App.Tests.Unit;

public class WindowShortcutResolverTests
{
    [Fact]
    public void AllKeysModifiersAndEditorStatesMatchLegacyExceptRemovedModeShortcut()
    {
        Assert.Equal(15, Enum.GetValues<KeyModifiers>().Aggregate(0, (bits, flag) => bits | (int)flag));
        var checkedCases = 0;
        foreach (var key in Enum.GetValues<Key>().Distinct())
            for (var modifiers = 0; modifiers < 16; modifiers++)
                for (var flags = 0; flags < 32; flags++)
                {
                    var context = new WindowShortcutContext((flags & 1) != 0, (flags & 2) != 0,
                        (flags & 4) != 0, (flags & 8) != 0, (flags & 16) != 0);
                    var expected = Legacy(key, (KeyModifiers)modifiers, context);
                    // Approved behavior change #1976; keep the frozen legacy oracle intact.
                    if (expected is WindowShortcut.ToggleRedactionMode or WindowShortcut.ToggleTextSelectionMode)
                        expected = WindowShortcut.None;
                    // #1977: editors own navigation and native edit keys, including combo-box input.
                    if ((context.TextBoxFocused || context.ComboBoxFocused) && expected is
                        (WindowShortcut.NextPage or WindowShortcut.PreviousPage or WindowShortcut.FirstPage or
                         WindowShortcut.LastPage or WindowShortcut.Undo or WindowShortcut.Redo or
                         WindowShortcut.SelectAllText or WindowShortcut.ToggleContinuousView or WindowShortcut.CopyText))
                        expected = WindowShortcut.None;
                    if (expected == WindowShortcut.ApplyRedaction && ((KeyModifiers)modifiers & KeyModifiers.Meta) != 0)
                        expected = WindowShortcut.None;
                    // #2315: Ctrl+G (without Shift) is Go to Page, new since the frozen oracle.
                    if (key == Key.G && ((KeyModifiers)modifiers & KeyModifiers.Control) != 0 &&
                        ((KeyModifiers)modifiers & KeyModifiers.Shift) == 0)
                        expected = WindowShortcut.FocusPageBox;
                    // #2326: Space and Shift+Space page, new since the frozen oracle.
                    if (key == Key.Space && ((KeyModifiers)modifiers & ~KeyModifiers.Shift) == 0)
                        expected = context.TextBoxFocused || context.ComboBoxFocused ? WindowShortcut.None
                            : ((KeyModifiers)modifiers & KeyModifiers.Shift) != 0 ? WindowShortcut.PreviousPage : WindowShortcut.NextPage;
                    // #2314: Go Back and Go Forward, new since the frozen oracle.
                    var mods = (KeyModifiers)modifiers;
                    var inEditor = context.TextBoxFocused || context.ComboBoxFocused;
                    if (key is Key.Left or Key.Right && (mods & KeyModifiers.Alt) != 0 &&
                        (mods & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) == 0)
                        expected = inEditor ? WindowShortcut.None : key == Key.Left ? WindowShortcut.GoBack : WindowShortcut.GoForward;
                    if (key is Key.OemOpenBrackets or Key.OemCloseBrackets && (mods & KeyModifiers.Control) != 0 &&
                        (mods & (KeyModifiers.Shift | KeyModifiers.Alt)) == 0)
                        expected = inEditor ? WindowShortcut.None : key == Key.OemOpenBrackets ? WindowShortcut.GoBack : WindowShortcut.GoForward;
                    // #2456: F1 is Help; Ctrl+/ (and Ctrl+?) lists the shortcuts; Ctrl+Q quits.
                    if (expected == WindowShortcut.ShowShortcuts)
                        expected = WindowShortcut.ShowDocumentation;
                    if (key == Key.OemQuestion && (mods & KeyModifiers.Control) != 0 && (mods & KeyModifiers.Alt) == 0)
                        expected = WindowShortcut.ShowShortcuts;
                    if (key == Key.Q && (mods & KeyModifiers.Control) != 0 && (mods & (KeyModifiers.Shift | KeyModifiers.Alt)) == 0)
                        expected = WindowShortcut.Quit;
                    // #2379: Ctrl+D bookmarks the page, new since the frozen oracle.
                    if (key == Key.D && (mods & KeyModifiers.Control) != 0 && (mods & (KeyModifiers.Shift | KeyModifiers.Alt)) == 0)
                        expected = WindowShortcut.BookmarkPage;
                    // #2457: Ctrl+T opens a document in a new tab, new since the frozen oracle.
                    if (key == Key.T && (mods & KeyModifiers.Control) != 0 && (mods & (KeyModifiers.Shift | KeyModifiers.Alt)) == 0)
                        expected = WindowShortcut.OpenInNewTab;
                    // #2643: Ctrl+V pastes on the page, new since the frozen oracle.
                    if (key == Key.V && (mods & KeyModifiers.Control) != 0 && (mods & (KeyModifiers.Shift | KeyModifiers.Alt)) == 0)
                        expected = inEditor ? WindowShortcut.None : WindowShortcut.Paste;
                    // #2316: F11 is Full Screen, new since the frozen oracle.
                    if (key == Key.F11 && mods == KeyModifiers.None)
                        expected = WindowShortcut.ToggleFullScreen;
                    // #2465: F6 and Shift+F6 move between the window's areas, new since the frozen oracle.
                    if (key == Key.F6 && (mods & ~KeyModifiers.Shift) == 0)
                        expected = mods == KeyModifiers.None ? WindowShortcut.NextArea : WindowShortcut.PreviousArea;
                    // #2324: with Shift too, L and R turn only the view.
                    if ((mods & (KeyModifiers.Control | KeyModifiers.Shift)) == (KeyModifiers.Control | KeyModifiers.Shift))
                    {
                        if (key == Key.L)
                            expected = WindowShortcut.RotateViewLeft;
                        if (key == Key.R)
                            expected = WindowShortcut.RotateViewRight;
                    }
                    // #2524: Ctrl+Alt+O (⌥⌘O, AltGr+O) no longer opens a file.
                    if (key == Key.O && expected == WindowShortcut.OpenFile && (mods & KeyModifiers.Alt) != 0)
                        expected = WindowShortcut.None;
                    // #2458: Ctrl+0 Fit Page, Ctrl+1 Actual Size, Ctrl+2 Fit Width (Acrobat Reader, SumatraPDF).
                    expected = expected switch
                    {
                        WindowShortcut.ZoomActualSize => WindowShortcut.ZoomFitPage,
                        WindowShortcut.ZoomFitWidth => WindowShortcut.ZoomActualSize,
                        WindowShortcut.ZoomFitPage => WindowShortcut.ZoomFitWidth,
                        _ => expected,
                    };
                    var actual = WindowShortcutResolver.Resolve(key, (KeyModifiers)modifiers, context);
                    Assert.True(actual == expected,
                        $"{key}, modifiers={modifiers}, context={flags}: expected {expected}, got {actual}");
                    checkedCases++;
                }
        Assert.True(checkedCases > 10000);
    }

    [Fact]
    public void Escape_PutsDownAnArmedAnnotationTool_AfterTheSearchBarAndNotInATextBox()
    {
        // #2494: Escape leaves the armed tool, as in other editors. The search bar closes first,
        // and a text box or combo box keeps its own Escape.
        WindowShortcut Escape(bool search, bool textBox, bool combo, bool armed) =>
            WindowShortcutResolver.Resolve(Key.Escape, KeyModifiers.None,
                new WindowShortcutContext(search, false, false, textBox, combo, armed));

        Assert.Equal(WindowShortcut.DisarmAnnotationTool, Escape(false, false, false, true));
        Assert.Equal(WindowShortcut.CloseSearch, Escape(true, false, false, true));
        Assert.Equal(WindowShortcut.None, Escape(false, true, false, true));
        Assert.Equal(WindowShortcut.None, Escape(false, false, true, true));
        Assert.Equal(WindowShortcut.None, Escape(false, false, false, false));
        Assert.Equal(WindowShortcut.None, WindowShortcutResolver.Resolve(Key.Escape, KeyModifiers.Shift,
            new WindowShortcutContext(false, false, false, false, false, true)));
    }

    [Fact]
    public void FullScreen_HasThePlatformsKey_AndEscapeAndTheArrowsWorkInIt()
    {
        // #2316: ⌃⌘F must not fall to ⌘F, Find. Escape has its other jobs first.
        WindowShortcut Press(Key key, KeyModifiers modifiers = KeyModifiers.None, bool full = true,
            bool search = false, bool textBox = false, bool armed = false, bool mac = false) =>
            WindowShortcutResolver.Resolve(key, modifiers,
                new WindowShortcutContext(search, false, false, textBox, false, armed, full), mac);

        Assert.Equal(WindowShortcut.ToggleFullScreen, Press(Key.F, KeyModifiers.Control | KeyModifiers.Meta, full: false, mac: true));
        Assert.Equal(WindowShortcut.ToggleSearch, Press(Key.F, KeyModifiers.Meta, mac: true));

        Assert.Equal(WindowShortcut.ToggleFullScreen, Press(Key.Escape));
        Assert.Equal(WindowShortcut.None, Press(Key.Escape, full: false));
        Assert.Equal(WindowShortcut.CloseSearch, Press(Key.Escape, search: true));
        Assert.Equal(WindowShortcut.DisarmAnnotationTool, Press(Key.Escape, armed: true));
        Assert.Equal(WindowShortcut.None, Press(Key.Escape, textBox: true));

        Assert.Equal(WindowShortcut.NextPage, Press(Key.Right));
        Assert.Equal(WindowShortcut.PreviousPage, Press(Key.Left));
        Assert.Equal(WindowShortcut.None, Press(Key.Right, full: false));
        Assert.Equal(WindowShortcut.None, Press(Key.Left, textBox: true));
        Assert.Equal(WindowShortcut.GoBack, Press(Key.Left, KeyModifiers.Alt));
    }

    [Fact]
    public void GoToPage_IsCtrlG_AndCmdOptionG_OnMac_WhereCmdGStaysFindNext()
    {
        var context = new WindowShortcutContext(false, false, false, false, false);
        Assert.Equal(WindowShortcut.FocusPageBox, WindowShortcutResolver.Resolve(Key.G, KeyModifiers.Control, context));
        Assert.Equal(WindowShortcut.FocusPageBox,
            WindowShortcutResolver.Resolve(Key.G, KeyModifiers.Meta | KeyModifiers.Alt, context, mac: true));
        Assert.Equal(WindowShortcut.FindNext, WindowShortcutResolver.Resolve(Key.G, KeyModifiers.Meta, context, mac: true));
    }

    [Theory]
    [InlineData(false, KeyModifiers.Control | KeyModifiers.Alt)]
    [InlineData(true, KeyModifiers.Meta | KeyModifiers.Alt)]
    public void OptionCommandO_DoesNotOpenAFile(bool mac, KeyModifiers modifiers)
    {
        // #2524: ⌥⌘O acted as ⌘O. On Windows Ctrl+Alt is AltGr, which types a letter on some layouts.
        var context = new WindowShortcutContext(false, false, false, false, false);
        Assert.Equal(WindowShortcut.None, WindowShortcutResolver.Resolve(Key.O, modifiers, context, mac));
        Assert.Equal(WindowShortcut.OpenFile,
            WindowShortcutResolver.Resolve(Key.O, mac ? KeyModifiers.Meta : KeyModifiers.Control, context, mac));
    }

    [Theory]
    [InlineData(Key.D0, "ZoomActualSize")]
    [InlineData(Key.D1, "ZoomFitWidth")]
    [InlineData(Key.D9, "ZoomFitPage")]
    [InlineData(Key.D2, "None")]
    [InlineData(Key.Q, "None")]
    [InlineData(Key.E, "UseSelectionForFind")]
    [InlineData(Key.OemQuestion, "ShowShortcuts")]
    public void Mac_UsesPreviewZoomKeys_AndLeavesQuitToAppKit(Key key, string expected)
    {
        // #2458: ⌘0 Actual Size and ⌘9 Zoom to Fit, as in Preview. #2456: ⌘Q is the
        // application menu's, ⌘E is Use Selection for Find.
        var context = new WindowShortcutContext(false, false, false, false, false);
        Assert.Equal(expected, WindowShortcutResolver.Resolve(key, KeyModifiers.Meta, context, mac: true).ToString());
    }

    [Theory]
    [InlineData(Key.O, "OpenFile")]
    [InlineData(Key.S, "SaveFile")]
    [InlineData(Key.F, "ToggleSearch")]
    [InlineData(Key.C, "CopyText")]
    [InlineData(Key.Z, "Undo")]
    public void MacCommandModifier_ResolvesPrimaryCommands(Key key, string expected)
    {
        Assert.Equal(expected, WindowShortcutResolver.Resolve(key, KeyModifiers.Meta,
            new(false, false, true, false, false), mac: true).ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EditorFocus_KeepsNativeEditingAndNavigation(bool combo)
    {
        var context = new WindowShortcutContext(false, false, true, !combo, combo);
        foreach (var mac in new[] { false, true })
            foreach (var key in new[] { Key.Up, Key.Down, Key.Home, Key.End, Key.PageUp, Key.PageDown })
                Assert.Equal(WindowShortcut.None, WindowShortcutResolver.Resolve(key, 0, context, mac));
        foreach (var key in new[] { Key.A, Key.C, Key.Z, Key.Y })
            Assert.Equal(WindowShortcut.None, WindowShortcutResolver.Resolve(key, KeyModifiers.Control, context));
        foreach (var key in new[] { Key.F, Key.A, Key.E, Key.P, Key.N })
            Assert.Equal(WindowShortcut.None, WindowShortcutResolver.Resolve(key, KeyModifiers.Control, context, mac: true));
        Assert.Equal(WindowShortcut.ToggleSearch, WindowShortcutResolver.Resolve(Key.F, KeyModifiers.Meta, context, mac: true));
    }

    [Fact]
    public void MacFindAndRedo_UseConventionalCommandChords()
    {
        var context = new WindowShortcutContext(false, false, true, false, false);
        Assert.Equal(WindowShortcut.FindNext, WindowShortcutResolver.Resolve(Key.G, KeyModifiers.Meta, context, true));
        Assert.Equal(WindowShortcut.FindPrevious, WindowShortcutResolver.Resolve(Key.G, KeyModifiers.Meta | KeyModifiers.Shift, context, true));
        Assert.Equal(WindowShortcut.Redo, WindowShortcutResolver.Resolve(Key.Z, KeyModifiers.Meta | KeyModifiers.Shift, context, true));
        Assert.Equal(WindowShortcut.None, WindowShortcutResolver.Resolve(Key.Z, KeyModifiers.Meta | KeyModifiers.Shift, context with { TextBoxFocused = true }, true));
    }

    /// <summary>#2643: on the page these are for the selected annotation; in a text box they are its own.</summary>
    [Theory]
    [InlineData(Key.X, KeyModifiers.Control, WindowShortcut.Cut, WindowShortcut.None)]
    [InlineData(Key.V, KeyModifiers.Control, WindowShortcut.Paste, WindowShortcut.Paste)]
    [InlineData(Key.Delete, KeyModifiers.None, WindowShortcut.DeleteAnnotation, WindowShortcut.None)]
    [InlineData(Key.Back, KeyModifiers.None, WindowShortcut.DeleteAnnotation, WindowShortcut.None)]
    internal void AnnotationKeys_ActOnThePage_NeverInATextBox(
        Key key, KeyModifiers modifiers, WindowShortcut selected, WindowShortcut nothingSelected)
    {
        WindowShortcut Resolve(bool annotation, bool typing) => WindowShortcutResolver.Resolve(
            key, modifiers, new WindowShortcutContext(false, false, false, typing, false, AnnotationSelected: annotation));

        Assert.Equal(selected, Resolve(annotation: true, typing: false));
        Assert.Equal(nothingSelected, Resolve(annotation: false, typing: false));
        Assert.Equal(WindowShortcut.None, Resolve(annotation: true, typing: true));
    }

    // Frozen predicates from pre-refactor MainWindow_KeyDown (8ab3b4e2), not the new binding table.
    // This checks matching; existing headless keyboard-effect tests check dispatch/focus/Handled.
    private static WindowShortcut Legacy(Key key, KeyModifiers modifiers, WindowShortcutContext context)
    {
        if (key == Key.O && modifiers.HasFlag(KeyModifiers.Control) && modifiers.HasFlag(KeyModifiers.Shift))
        {
            return WindowShortcut.ToggleOutline;
        }
        if (key == Key.T && modifiers.HasFlag(KeyModifiers.Control) && modifiers.HasFlag(KeyModifiers.Shift))
        {
            return WindowShortcut.ToggleThumbnails;
        }
        if (key == Key.O && modifiers.HasFlag(KeyModifiers.Control))
        {
            return WindowShortcut.OpenFile;
        }
        if (key == Key.S && modifiers.HasFlag(KeyModifiers.Control) && !modifiers.HasFlag(KeyModifiers.Shift))
        {
            return WindowShortcut.SaveFile;
        }
        if (key == Key.S && modifiers.HasFlag(KeyModifiers.Control) && modifiers.HasFlag(KeyModifiers.Shift))
        {
            return WindowShortcut.SaveAs;
        }
        if (key == Key.W && modifiers.HasFlag(KeyModifiers.Control))
        {
            return WindowShortcut.CloseDocument;
        }
        if (key == Key.P && modifiers.HasFlag(KeyModifiers.Control))
        {
            return WindowShortcut.Print;
        }
        if (key == Key.E && modifiers.HasFlag(KeyModifiers.Control))
        {
            return WindowShortcut.UseSelectionForFind; // #2456: Export Current Page until then
        }
        if (key == Key.OemComma && modifiers.HasFlag(KeyModifiers.Control))
        {
            return WindowShortcut.ShowPreferences;
        }
        if (key == Key.F1)
        {
            return WindowShortcut.ShowShortcuts;
        }
        if (key == Key.F && modifiers.HasFlag(KeyModifiers.Control))
        {
            return WindowShortcut.ToggleSearch;
        }
        if (key == Key.F3 && !modifiers.HasFlag(KeyModifiers.Shift))
        {
            return WindowShortcut.FindNext;
        }
        if (key == Key.F3 && modifiers.HasFlag(KeyModifiers.Shift))
        {
            return WindowShortcut.FindPrevious;
        }
        if (key == Key.Escape && context.SearchVisible)
        {
            return WindowShortcut.CloseSearch;
        }
        if ((key == Key.Enter || key == Key.Return) &&
            !modifiers.HasFlag(KeyModifiers.Control) &&
            !modifiers.HasFlag(KeyModifiers.Shift) &&
            !modifiers.HasFlag(KeyModifiers.Alt) &&
            context.RedactionMode)
        {
            if (context.TextBoxFocused || context.ComboBoxFocused) return WindowShortcut.None;
            return WindowShortcut.ApplyRedaction;
        }
        if (key == Key.L && modifiers.HasFlag(KeyModifiers.Control))
        {
            return WindowShortcut.RotatePageLeft;
        }
        if (key == Key.R && !modifiers.HasFlag(KeyModifiers.Control) &&
            !modifiers.HasFlag(KeyModifiers.Shift) && !modifiers.HasFlag(KeyModifiers.Alt))
        {
            return WindowShortcut.ToggleRedactionMode;
        }
        if (key == Key.R && modifiers.HasFlag(KeyModifiers.Control))
        {
            return WindowShortcut.RotatePageRight;
        }
        if (key == Key.D0 && modifiers.HasFlag(KeyModifiers.Control))
        {
            return WindowShortcut.ZoomActualSize;
        }
        if (key == Key.D1 && modifiers.HasFlag(KeyModifiers.Control))
        {
            return WindowShortcut.ZoomFitWidth;
        }
        if (key == Key.D2 && modifiers.HasFlag(KeyModifiers.Control))
        {
            return WindowShortcut.ZoomFitPage;
        }
        if ((key == Key.OemPlus || key == Key.Add) && modifiers.HasFlag(KeyModifiers.Control))
        {
            return WindowShortcut.ZoomIn;
        }
        if ((key == Key.OemMinus || key == Key.Subtract) && modifiers.HasFlag(KeyModifiers.Control))
        {
            return WindowShortcut.ZoomOut;
        }
        if (key == Key.T && !modifiers.HasFlag(KeyModifiers.Control) &&
            !modifiers.HasFlag(KeyModifiers.Shift) && !modifiers.HasFlag(KeyModifiers.Alt))
        {
            if (context.TextBoxFocused) return WindowShortcut.None;
            return WindowShortcut.ToggleTextSelectionMode;
        }
        if (key == Key.PageDown || (key == Key.Down && !modifiers.HasFlag(KeyModifiers.Control)))
        {
            return WindowShortcut.NextPage;
        }
        if (key == Key.PageUp || (key == Key.Up && !modifiers.HasFlag(KeyModifiers.Control)))
        {
            return WindowShortcut.PreviousPage;
        }
        if (key == Key.Home)
        {
            return WindowShortcut.FirstPage;
        }
        if (key == Key.End)
        {
            return WindowShortcut.LastPage;
        }
        if (key == Key.Z && modifiers.HasFlag(KeyModifiers.Control) &&
            !modifiers.HasFlag(KeyModifiers.Shift))
        {
            if (context.TextBoxFocused) return WindowShortcut.None;
            return WindowShortcut.Undo;
        }
        if (key == Key.Y && modifiers.HasFlag(KeyModifiers.Control))
        {
            if (context.TextBoxFocused) return WindowShortcut.None;
            return WindowShortcut.Redo;
        }
        if (key == Key.A && modifiers.HasFlag(KeyModifiers.Control) &&
            !modifiers.HasFlag(KeyModifiers.Shift))
        {
            if (context.TextBoxFocused) return WindowShortcut.None;
            return WindowShortcut.SelectAllText;
        }
        if (key == Key.C && modifiers.HasFlag(KeyModifiers.Control) &&
            modifiers.HasFlag(KeyModifiers.Shift))
        {
            if (context.TextBoxFocused) return WindowShortcut.None;
            return WindowShortcut.ToggleContinuousView;
        }
        if (key == Key.C && modifiers.HasFlag(KeyModifiers.Control) &&
            !modifiers.HasFlag(KeyModifiers.Shift))
        {
            if (!context.CanCopyText) return WindowShortcut.None;
            return WindowShortcut.CopyText;
        }
        return WindowShortcut.None;
    }
}
