using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Themes.Fluent2;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2736: a closed drop-down shows its whole value in a field as low as real forms have. It draws the value while it
/// has the focus, and always for a field the page draws no text for.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class FormFieldDropDownFitTests
{
    private const double ListFontSize = 14;

    private sealed class Sink : IFormFieldEditSink
    {
        public bool AdmitEdit() => true;
        public void EditStored(PdfField field, string? newValue, string? oldValue) { }
        public void EditRejected(string fieldName, string message) { }
    }

    [FixedAvaloniaTheory]
    [InlineData(200, 40, false, true)]
    [InlineData(120, 18, false, true)]
    [InlineData(120, 18, false, false)]
    [InlineData(60, 12, false, true)]
    [InlineData(40, 8, false, true)]
    [InlineData(120, 18, true, true)]
    [InlineData(60, 12, true, true)]
    [InlineData(60, 12, false, true, 3)]
    [InlineData(60, 12, true, true, 3)]
    public void TheChosenValue_IsShownWhole(double width, double height, bool typed, bool fluent2, double zoomedOutFrom = 1)
    {
        var authored = PdfDocument.CreateNew();
        authored.Pages.AddBlank(612, 792);
        var field = authored.AddChoiceField(1, new PdfRectangle(100, 600, 100 + width, 600 + height), "State", ["Maine", "Ohio"], "Maine");
        if (typed)
            field.RawDictionary.SetInt("Ff", field.RawDictionary.GetDirectInt("Ff", 0) | 1 << 18);
        field.RawDictionary.Remove("AP");
        using var document = PdfDocument.Open(authored.SaveToBytes());
        field = document.GetAcroForm()!.FindField("State")!;
        field.TakesTypedChoice.Should().Be(typed, "fixture sanity");

        var combo = (ComboBox)FormFieldInputFactory.Build(field, width * zoomedOutFrom, height * zoomedOutFrom, 0, new Sink())!;
        var window = new Window { Width = 400, Height = 300, Content = new Canvas { Children = { combo } } };
        if (fluent2)
            window.Styles.Add(new Fluent2Theme());
        window.Show();
        try
        {
            window.UpdateLayout();
            FormFieldInputFactory.Resize(combo, width, height);
            window.UpdateLayout();

            combo.Bounds.Size.Should().Be(new Size(width, height));
            var value = combo.GetVisualDescendants().OfType<Control>()
                .Where(c => c is TextBlock { Text: "Maine" } or global::Avalonia.Controls.Presenters.TextPresenter { Text: "Maine" })
                .Single(c => c.IsEffectivelyVisible);
            var text = value is TextBlock block ? block.TextLayout : ((global::Avalonia.Controls.Presenters.TextPresenter)value).TextLayout;

            // The part of the value left when everything around it has cut it to its own bounds.
            var shown = new Rect(0, 0, text.Width, text.Height);
            for (Visual at = value; at != combo; at = at.GetVisualParent()!)
                shown = shown.Intersect(new Rect(at.Bounds.Size)).TransformToAABB(at.TransformToVisual(at.GetVisualParent()!)!.Value);
            shown = shown.Intersect(new Rect(combo.Bounds.Size));
            shown.Width.Should().BeApproximately(text.Width, 0.6);
            shown.Height.Should().BeApproximately(text.Height, 0.6);

            combo.IsDropDownOpen = true;
            window.UpdateLayout();
            combo.ContainerFromIndex(1)!.GetVisualDescendants().OfType<TextBlock>().First()
                .FontSize.Should().Be(ListFontSize, "the open list is the app's, not the page's");
        }
        finally
        {
            window.Close();
        }
    }
}
