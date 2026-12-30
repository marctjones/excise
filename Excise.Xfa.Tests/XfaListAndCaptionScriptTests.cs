using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Xfa;
using static Excise.Core.Tests.Xfa.XfaButtonTests;
using static Excise.Core.Tests.Xfa.XfaJavaScriptTests;

namespace Excise.Core.Tests.Xfa;

/// <summary>#2924: what real forms' scripts do with choice lists, captions and typed dates.</summary>
public class XfaListAndCaptionScriptTests
{
    private const string OneColumn = "<items><text>Ohio</text><text>Utah</text></items>";
    private const string TwoColumns = "<items><text>Ohio</text><text>Utah</text></items><items save=\"1\"><text>OH</text><text>UT</text></items>";

    private static string List(string name, int row, string inner = "") => Field(name, row, "<ui><choiceList/></ui>", inner);

    private static string Caption(string text) => $"<caption reserve=\"30mm\"><value><text>{text}</text></value></caption>";

    private static XfaFieldInfo Info(PdfDocument document, string name) => document.XfaFillSession!.Find(Path(name))!;

    private static string Items(PdfDocument document, string name) => string.Join(",", Info(document, name).Items.Select(i => i.Display + "=" + i.Save));

    [Theory]
    [InlineData(TwoColumns, "L.clearItems(); L.addItem('Iowa & more', 'I=A'); L.addItem('Texas');", "Iowa & more=I=A,Texas=Texas")]
    [InlineData(OneColumn, "L.addItem(5);", "Ohio=Ohio,Utah=Utah,5=5")]
    [InlineData(OneColumn, "A.rawValue = L.deleteItem(0) + ' ' + L.deleteItem(7);", "Utah=Utah")]
    [InlineData(OneColumn, "var items = xfa.form.resolveNode('form1.L.#items'); items.nodes.remove(items.nodes.item(1));", "Ohio=Ohio")]
    [InlineData("", "L.addItem('One'); L.addItem('Two');", "One=One,Two=Two")]
    public void AScriptFillsAChoiceList_AndOneUndoTakesItBack(string items, string source, string expected)
    {
        using var document = Form(Click("Go", 1, source) + TextField("A", 1) + List("L", 2, items));
        var before = Items(document, "L");
        var change = Press(document, "Go")!;
        Problems(document).Should().BeEmpty();
        Items(document, "L").Should().Be(expected);

        Set(document, "A", "x");   // a new layout keeps it
        Items(document, "L").Should().Be(expected);

        var undo = XfaFormWork.Restore(document, change.Before);
        undo.Run(default, TestContext.Current.CancellationToken);
        undo.Apply();
        Items(document, "L").Should().Be(before);
    }

    [Theory]
    [InlineData(TwoColumns, "L.resolveNodes('#items[1].#text[*]').length + L.resolveNodes('#items[1].#text[*]').item(1).value", "2UT")]
    [InlineData(TwoColumns, "xfa.resolveNode('form1.L.#items.#text[1]').value", "Utah")]
    [InlineData(OneColumn, "xfa.resolveNode('form1.L.#items').nodes.length + '/' + L.resolveNodes('#items[1].#text[*]').length", "2/0")]
    [InlineData(OneColumn, "xfa.resolveNode('form1.L.#items.#text[9]')", "")]
    public void AScriptReadsTheItems(string items, string source, string expected)
    {
        using var document = Form(Click("Go", 1, $"A.rawValue = {source};") + TextField("A", 1) + List("L", 2, items));
        Press(document, "Go");
        Problems(document).Should().BeEmpty();
        Value(document, "A").Should().Be(expected);
    }

    [Fact]
    public void AnItemAScriptAdded_CanBeChosen_AndIsThereAfterSaving()
    {
        using var document = Form(Click("Go", 1, "L.clearItems(); L.addItem('Iowa', 'IA');") + List("L", 1, TwoColumns));
        Press(document, "Go");
        Set(document, "L", "Iowa");
        Value(document, "L").Should().Be("IA");

        using var saved = Open(document.SaveToBytes(), out _);
        Items(saved, "L").Should().Be("Iowa=IA");
        Value(saved, "L").Should().Be("IA");
    }

    [Fact]
    public void AnOpeningScriptThatAddsItems_DoesNotAddThemAgainAfterAnEntry()
    {
        using var document = Form(Click("Go", 1, "L.addItem('Late');") + TextField("A", 1) + List("L", 2, OneColumn + On("initialize", "this.addItem('Early');")));
        Items(document, "L").Should().Be("Ohio=Ohio,Utah=Utah,Early=Early");
        Press(document, "Go");
        Set(document, "A", "x");
        Items(document, "L").Should().Be("Ohio=Ohio,Utah=Utah,Early=Early,Late=Late");
    }

    [Theory]
    [InlineData("L.clearItems(); nothing.there();")]
    [InlineData("for (var i = 0; i < 100000; i++) L.addItem('x' + i);")]
    [InlineData("L.clearItems(); var i = L.resolveNode('#items'); i.nodes.remove(A);")]
    [InlineData("L.clearItems(); L.addItem(null);")]
    public void AScriptThatFails_LeavesTheListAsItWas(string source)
    {
        using var document = Form(Click("Go", 1, source) + TextField("A", 1) + List("L", 2, OneColumn));
        Press(document, "Go");
        Problems(document).Should().ContainSingle();
        Items(document, "L").Should().Be("Ohio=Ohio,Utah=Utah");
    }

    [Theory]
    [InlineData("F.caption.value.text.value = 'New name';")]
    [InlineData("F.caption.value.text = 'New name';")]
    [InlineData("xfa.resolveNode('form1.F.caption.value.#text').value = 'New name';")]
    public void AScriptSetsACaption_WhichIsDrawn_ReadAndSaved(string source)
    {
        using var document = Form(Click("Go", 1, source + " A.rawValue = F.caption.value.text.value;") + TextField("A", 1) + TextField("F", 2, Caption("Old name")));
        document.GetPage(1).Text.Should().Contain("Old name");
        Press(document, "Go");
        Problems(document).Should().BeEmpty();
        Value(document, "A").Should().Be("New name");
        Info(document, "F").Label.Should().Be("New name");

        using var saved = Open(document.SaveToBytes(), out _);
        Set(saved, "F", "x");
        saved.GetPage(1).Text.Should().Contain("New name").And.NotContain("Old name");
    }

    [Theory]
    [InlineData("F.caption.font.typeface = 'Yuvraj';")]
    [InlineData("A.caption.value.text.value = 'New';")]
    [InlineData("F.caption.value.text.value = 5;")]
    public void ACaptionThatCantBeShown_EndsTheScript(string source)
    {
        using var document = Form(Click("Go", 1, "F.caption.value.text.value = 'New name'; " + source) + TextField("A", 1) + TextField("F", 2, Caption("Old name")));
        Press(document, "Go");
        Problems(document).Should().ContainSingle();
        Info(document, "F").Label.Should().Be("Old name");
    }

    /// <summary>A lease from Ontario checks its dates this way.</summary>
    [Theory]
    [InlineData("2024/02/29", "2024/02/29", 0)]
    [InlineData("2023/02/29", "", 1)]
    [InlineData("soon", "", 1)]
    public void ATypedDate_IsCheckedWithAcrobatsDateFunction(string typed, string stays, int messages)
    {
        using var document = Form(TextField("D", 1, On("exit",
            "var d = util.scand('yyyy/mm/dd', xfa.event.target.formattedValue); if (!d) { xfa.host.messageBox('Not a date'); xfa.host.resetData(xfa.event.target.somExpression); }")));
        Set(document, "D", typed);
        Problems(document).Should().BeEmpty();
        Value(document, "D").Should().Be(stays);
        document.XfaFillSession!.TakeNewMessages().Should().HaveCount(messages);
    }

    [Fact]
    public void AnOpeningScript_KnowsWhereItIs()
    {
        using var document = Open(Pdf(TextField("A", 1, On("initialize", "this.rawValue = this.somExpression;"))), out var result);
        result.ScriptFailures.Should().BeEmpty();
        Value(document, "A").Should().Be("xfa[0].form[0].form1[0].A[0]");
    }
}
