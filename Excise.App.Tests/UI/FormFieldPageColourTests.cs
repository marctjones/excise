using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Editing;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2274: text typed into a form field, and into a sticky note, is drawn dark on a light box in the
/// app's Dark appearance as in Light, focused and not. The app's theme is Fluent 2, which this
/// host's TestApp does not load (it loads plain Fluent), so each window loads it explicitly; plain
/// Fluent, which colours the same template states from the same keys, is checked too. The oracle is
/// the rendered pixels of the box, not the control's properties: the template's state styles set
/// template parts directly and outrank them. The typewriter editor (#780) is text on the page too.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class FormFieldPageColourTests
{
    private const string W9Line1 = "topmostSubform[0].Page1[0].f1_01[0]";
    private const string Typed = "MWMWMWMW";

    private sealed class Sink : IFormFieldEditSink
    {
        public bool AdmitEdit() => true;
        public void EditStored(PdfField field, string? newValue, string? oldValue) { }
        public void EditRejected(string fieldName, string message) { }
    }

    private static Window ThemedWindow(Control content, bool dark, bool fluent2)
    {
        var window = new Window
        {
            Width = 420,
            Height = 220,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            Content = content,
        };
        if (fluent2)
            window.Styles.Add(new global::Avalonia.Themes.Fluent2.Fluent2Theme());
        return window;
    }

    /// <summary>State colours must be read settled (headless time does not run a brush transition).</summary>
    private static void StopTransitions(Control root)
    {
        root.Transitions = new Transitions();
        foreach (var animatable in root.GetVisualDescendants().OfType<Animatable>())
            animatable.Transitions = new Transitions();
    }

    /// <summary>
    /// The box's inside, rendered: its most common colour must be light (the page, a white editing box
    /// or the faint field tint), and the text must leave dark ink on it.
    /// </summary>
    private static void TextShouldBeDarkOnLight(Window window, Control box, string state, double minInk = 0.02)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame()!;
        using var bitmap = AnnotationPlacementAccuracyTests.Decode(frame);
        var origin = box.TranslatePoint(default, window)!.Value;
        var scale = bitmap.Width / window.Bounds.Width;
        int x0 = (int)((origin.X + 4) * scale), y0 = (int)((origin.Y + 4) * scale);
        int x1 = (int)((origin.X + box.Bounds.Width - 4) * scale), y1 = (int)((origin.Y + box.Bounds.Height - 4) * scale);

        static double Luminance(SKColor c) => (0.2126 * c.Red + 0.7152 * c.Green + 0.0722 * c.Blue) / 255.0;
        var pixels = (from y in Enumerable.Range(y0, y1 - y0) from x in Enumerable.Range(x0, x1 - x0) select bitmap.GetPixel(x, y)).ToList();
        var background = pixels.GroupBy(c => c).OrderByDescending(g => g.Count()).First().Key;
        var ink = pixels.Count(c => Luminance(c) < 0.35) / (double)pixels.Count;

        Luminance(background).Should().BeGreaterThan(0.75, $"{state}: the box is drawn light, as on the page (was {background})");
        ink.Should().BeGreaterThan(minInk, $"{state}: the typed text is drawn dark on it");
    }

    [FixedAvaloniaTheory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void W9FieldInput_TypedTextIsDarkOnALightBox_FocusedAndNot(bool dark, bool fluent2)
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "federal", "irs-w9.pdf");
        OracleTools.Require(path != null, "corpus file test-pdfs/federal/irs-w9.pdf");
        using var document = PdfDocument.Open(path!);
        var field = document.GetAcroForm()!.FindField(W9Line1)!;
        FormFieldInputFactory.PageTextColour(field).Should().Be(Colors.Black, "fixture sanity: line 1's /DA sets black");

        var input = (TextBox)FormFieldInputFactory.Build(field, 360, 40, 0, new Sink())!;
        var other = new TextBox { Width = 100 };
        var page = new Canvas { Width = 400, Height = 80, Background = Brushes.White };
        Canvas.SetLeft(input, 20);
        Canvas.SetTop(input, 20);
        page.Children.Add(input);
        var window = ThemedWindow(new StackPanel { Children = { page, other } }, dark, fluent2);
        window.Show();
        try
        {
            window.UpdateLayout();
            StopTransitions(input);
            input.Focus();
            window.KeyTextInput(Typed);
            input.Text.Should().Be(Typed, "fixture sanity: the keys reached the input");
            var theme = $"{(dark ? "Dark" : "Light")}, {(fluent2 ? "Fluent 2" : "Fluent")}";
            TextShouldBeDarkOnLight(window, input, $"focused ({theme})");

            other.Focus();
            input.IsKeyboardFocusWithin.Should().BeFalse("fixture sanity: the focus moved off the field");
            TextShouldBeDarkOnLight(window, input, $"unfocused ({theme})");
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class TypewriterSink : ITypewriterEditSink
    {
        public void TextEdited(Excise.Core.Editing.PdfTypewriterTextOperation operation, string text) { }
        public void DeleteRequested(Excise.Core.Editing.PdfTypewriterTextOperation operation) { }
        public void BoundsChanged(Excise.Core.Editing.PdfTypewriterTextOperation operation, Rect dipRect) { }
        public void FocusEntered(Excise.Core.Editing.PdfTypewriterTextOperation operation) { }
        public void FocusLeft(Excise.Core.Editing.PdfTypewriterTextOperation operation) { }
        public void ReleaseEditorFocus() { }
        public Rect NormalizeDipRect(PdfTypewriterTextOperation operation, Rect dipRect) => dipRect;
    }

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void TypewriterEditor_TextIsDarkOnThePage_EditingAndNot(bool dark)
    {
        var operation = Excise.Core.Editing.PdfTypewriterTextOperation.Create(1, new PdfRectangle(20, 20, 300, 60), Typed);
        var page = new Canvas { Width = 400, Height = 80, Background = Brushes.White };
        var box = new TypewriterEditorBox(operation, new Rect(20, 10, 320, 56), 1.5, page, new TypewriterSink());
        Canvas.SetLeft(box.Shell, 20);
        Canvas.SetTop(box.Shell, 10);
        page.Children.Add(box.Shell);
        var other = new TextBox { Width = 100 };
        var window = ThemedWindow(new StackPanel { Children = { page, other } }, dark, fluent2: true);
        window.Show();
        try
        {
            window.UpdateLayout();
            StopTransitions(box.Shell);
            box.ApplyChrome(true);
            box.Editor.Focus();
            box.Editor.IsKeyboardFocusWithin.Should().BeTrue("fixture sanity: the editor has the focus");
            TextShouldBeDarkOnLight(window, box.Editor, $"editing ({(dark ? "Dark" : "Light")})");

            other.Focus();
            TextShouldBeDarkOnLight(window, box.Editor, $"not editing ({(dark ? "Dark" : "Light")})");
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void StickyNoteEditor_TextIsDarkOnTheNote_FocusedAndNot(bool dark)
    {
        var vm = new StickyNotePopupViewModel(
            pageNumber: 1,
            rect: new PdfRectangle(20, 20, 220, 170),
            displayRect: new PdfRectangle(20, 20, 220, 170),
            initialText: Typed,
            onCommit: _ => Task.CompletedTask);
        var view = new StickyNotePopupView { DataContext = vm, HorizontalAlignment = HorizontalAlignment.Left };
        var other = new TextBox { Width = 100 };
        var window = ThemedWindow(new StackPanel { Children = { view, other } }, dark, fluent2: true);
        window.Show();
        try
        {
            window.UpdateLayout();
            var box = view.FindControl<TextBox>("NoteTextBox")!;
            StopTransitions(box);
            box.Focus();
            box.IsKeyboardFocusWithin.Should().BeTrue("fixture sanity: the note's editor has the focus");
            // One short line in the card's whole editor: unselected, dark text covers about
            // 1 % of the box, and light text (the #2274 defect) none.
            TextShouldBeDarkOnLight(window, box, $"focused ({(dark ? "Dark" : "Light")})", minInk: 0.005);

            other.Focus();
            TextShouldBeDarkOnLight(window, box, $"unfocused ({(dark ? "Dark" : "Light")})", minInk: 0.005);
        }
        finally
        {
            window.Close();
        }
    }
}
