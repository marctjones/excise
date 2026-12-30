using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Excise.App.ViewModels;
using Excise.Avalonia.Controls;
using Excise.Objects.Primitives;

namespace Excise.App.Views;

/// <summary>
/// Lays the text-box editor (#2455, #2840) over the box's on-screen rect.
/// </summary>
internal sealed class MainWindowFreeTextEditor
{
    private readonly MainWindow _window;

    internal MainWindowFreeTextEditor(MainWindow window) => _window = window;

    /// <summary>
    /// Lays the text-box editor (#2455) over the box's on-screen rect, with the font size and
    /// 2 pt inset the saved FreeText appearance uses (<c>PdfAnnotationAuthoring</c>), scaled to
    /// the zoom, so the text does not move when it becomes an annotation.
    /// <see cref="PdfViewerControl.GetViewerPositionForPageRect"/> is the one coordinate
    /// conversion; the scale is the ratio of the rect it returns to the rect in points.
    /// </summary>
    internal void RepositionFreeTextEditor(MainWindowViewModel viewModel)
    {
        var editor = viewModel.Annotations.FreeTextEditor;
        if (editor == null)
            return;

        var host = _window.FindControl<Border>("FreeTextEditorHost");
        var documentArea = _window.FindControl<Control>("DocumentArea");
        var viewer = _window.Viewer;
        if (host == null || documentArea == null || viewer == null)
            return;

        var dips = viewer.GetViewerPositionForPageRect(editor.PageNumber, editor.Rect);
        if (dips == null)
            return;

        var anchor = new Point(dips.Value.Left, dips.Value.Top);
        var inDocumentArea = viewer.TranslatePoint(anchor, documentArea) ?? anchor;
        // Not clamped to the area: a box scrolled half out of view stays on its page.
        host.Margin = new Thickness(inDocumentArea.X, inDocumentArea.Y, 0, 0);

        // The viewer only ever enlarges a rect it maps (to a minimum editing size), so the smaller
        // of the two ratios is the zoom.
        var points = editor.Rect.Normalize();
        var scale = points.Width > 0 && points.Height > 0
            ? Math.Min(dips.Value.Width / points.Width, dips.Value.Height / points.Height)
            : 1;
        editor.BoxWidthDips = Math.Max(1, dips.Value.Width);
        editor.BoxHeightDips = Math.Max(1, dips.Value.Height);
        editor.FontSizeDips = Math.Max(1, editor.FontSizePoints * scale);
        if (host.Child is ContentControl { Presenter.Child: Control view } &&
            view.FindControl<TextBox>("FreeTextBox") is { } textBox)
        {
            // The appearance puts the first baseline 0.8 font sizes below the inset; the text
            // box puts it one ascent below its top padding. Match them, so the text does not
            // ride up to the box's edge while typing and then jump when it is saved.
            var inset = FreeTextInsetPoints * scale;
            var top = inset + 0.8 * editor.FontSizeDips - AscentDips(textBox, editor.FontSizeDips);
            textBox.Padding = new Thickness(inset, Math.Max(0, top), inset, inset);
        }
    }

    /// <summary>The ascent, in DIPs, of the first font of <paramref name="textBox"/>'s family that resolves.</summary>
    private static double AscentDips(TextBox textBox, double fontSize)
    {
        var typeface = new Typeface(textBox.FontFamily, textBox.FontStyle, textBox.FontWeight);
        return FontManager.Current.TryGetGlyphTypeface(typeface, out var glyphs) && glyphs.Metrics.DesignEmHeight > 0
            ? -glyphs.Metrics.Ascent * fontSize / glyphs.Metrics.DesignEmHeight
            : 0.8 * fontSize;
    }

    /// <summary>The FreeText appearance's text inset in points: no border plus 2 pt (<c>BuildFreeTextAppearanceStream</c>).</summary>
    private const double FreeTextInsetPoints = 2;
}
