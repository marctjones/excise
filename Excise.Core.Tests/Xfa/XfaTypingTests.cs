using AwesomeAssertions;
using Excise.Core.Xfa;
using static Excise.Core.Tests.Xfa.XfaJavaScriptTests;

namespace Excise.Core.Tests.Xfa;

/// <summary>#2878: change scripts that read what was just typed, <c>xfa.event.change</c>, see an entry letter by letter.</summary>
public class XfaTypingTests
{
    private const string DigitsOnly = "if (xfa.event.change.match(/[0-9]/) == null) xfa.event.change = '';";

    // How a real form puts the hyphen into a US postal code.
    private const string PostalCode = """
        if (xfa.event.change.match(/[0-9\-]/) == null) xfa.event.change = "";
        if (xfa.event.change == "-" && xfa.event.selEnd != 5) xfa.event.change = "";
        if (xfa.event.change.match(/[0-9]/) != null && xfa.event.newText.length == 6 && xfa.event.selEnd == 5)
            xfa.event.change = "-" + xfa.event.change;
        if (xfa.event.newText.length > 10) xfa.event.change = "";
        """;

    [Theory]
    [InlineData(DigitsOnly, "", "12345", "12345")]
    [InlineData(DigitsOnly, "", "1a2 b3", "123")]
    [InlineData(DigitsOnly, "", "abc", "")]
    [InlineData(DigitsOnly, "123", "1x23", "123")]
    [InlineData(DigitsOnly, "123", "13", "13")]
    [InlineData(DigitsOnly, "abc", "a9c", "a9c")]
    [InlineData("if (xfa.event.newText.length > 4) xfa.event.change = '';", "", "abcdef", "abcd")]
    [InlineData("if (xfa.event.fullText.length > 4) { xfa.event.change = ''; xfa.event.selStart = xfa.event.selEnd = 0; xfa.event.commitKey }", "", "abcdef", "abcd")]
    [InlineData("xfa.event.change = xfa.event.change.toUpperCase();", "", "straße", "STRASSE")]
    [InlineData(PostalCode, "", "123456789", "12345-6789")]
    [InlineData(PostalCode, "", "12-345-67890123", "12345-6789")]
    [InlineData("function f(e) { if (e.change == 'x') e.change = 'yy'; } f(xfa.event);", "", "axb", "ayyb")]
    [InlineData("while (xfa.event.change.length < 3) xfa.event.change += '.';", "", "ab", "a..b..")]
    public void AChangeScript_SeesEachLetter_AndSaysWhatStays(string script, string before, string typed, string stays)
    {
        using var document = Form(TextField("A", 1, On("change", script) + On("exit", "B.rawValue = this.rawValue + '|' + xfa.event.newText;")) + TextField("B", 2),
            $"<A>{before}</A>");

        Set(document, "A", typed);

        var session = document.XfaFillSession!;
        session.TakeNewScriptProblems().Should().BeEmpty();
        Stored(document, "A").Should().Be(stays);
        Value(document, "A").Should().Be(stays);
        if (stays.Length > 0)
            Stored(document, "B").Should().Be($"{stays}|{stays}", "a later script sees what stayed");
        session.TakeNewMessages().Should().HaveCount(stays == typed ? 0 : 1);
    }

    [Fact]
    public void WhatTheFormTookOut_IsSaid_AndOneUndoTakesTheEntryBack()
    {
        using var document = Form(TextField("A", 1, On("change", DigitsOnly)), "<A>5</A>");

        Set(document, "A", "12ab");

        document.XfaFillSession!.TakeNewMessages().Should().Equal("The form changed \"12ab\" in 'A' to \"12\".");
        document.XfaFillSession!.LastChange!.Before.PutBack(document);
        Stored(document, "A").Should().Be("5");
    }

    [Fact]
    public void AScriptThatOnlyWantsTheNewText_RunsOnce()
    {
        using var document = Form(TextField("A", 1, On("change", "B.rawValue = (B.rawValue || '') + xfa.event.newText + ';';")) + TextField("B", 2));
        Set(document, "A", "abc");
        Stored(document, "B").Should().Be("abc;");
    }

    [Fact]
    public void AScriptThatRunsForEachLetter_LeavesNothingOfTheRunBefore()
    {
        using var document = Form(
            TextField("A", 1, On("change", "B.rawValue = (B.rawValue || '') + '+'; xfa.host.messageBox('Hello'); if (xfa.event.change == 'z') xfa.event.change = '';"))
            + TextField("B", 2));
        Set(document, "A", "abc");
        Stored(document, "B").Should().Be("+++");
        document.XfaFillSession!.TakeNewMessages().Should().Equal("Hello");
    }

    [Fact]
    public void TextTheFieldCannotTake_KeepsTheEntry_AndIsNamed()
    {
        using var document = Form("<field name=\"A\" w=\"3in\" h=\"0.3in\"><ui><numericEdit/></ui><value><decimal/></value>"
            + On("change", "if (xfa.event.change == '1') xfa.event.change = 'x';") + "</field>");
        Set(document, "A", "12");
        Stored(document, "A").Should().Be("12");
        document.XfaFillSession!.TakeNewScriptProblems().Should().ContainSingle().Which.Should().Contain("x2");
    }

    [Theory]
    [InlineData("exit", "B.rawValue = xfa.event.change;")]
    [InlineData("exit", "B.rawValue = xfa.event.commitKey;")]
    [InlineData("change", "xfa.event.newText = 'x';")]
    [InlineData("change", "B.rawValue = xfa.event.shift;")]
    [InlineData("change", "xfa.event.change = xfa.event.target;")]
    public void WhatExciseDoesNotKnow_EndsTheScript(string activity, string script)
    {
        using var document = Form(TextField("A", 1, On(activity, script)) + TextField("B", 2));
        Set(document, "A", "x");
        document.XfaFillSession!.TakeNewScriptProblems().Should().ContainSingle();
        Stored(document, "A").Should().Be("x");
        Stored(document, "B").Should().BeEmpty();
    }

    [Fact]
    public void AnEndlessLoopOverALetter_IsStopped_AndTheEntryKept()
    {
        using var document = Form(TextField("A", 1, On("change", "while (true) { xfa.event.change = 'q'; }")));
        Set(document, "A", "ab");
        document.XfaFillSession!.TakeNewScriptProblems().Should().ContainSingle().Which.Should().Contain("stopped");
        Stored(document, "A").Should().Be("ab");
    }

    [Theory]
    [InlineData("a😀b", "a😁b")]
    [InlineData("aa", "aaa")]
    [InlineData("", "x\ny")]
    [InlineData("abc", "")]
    public void Keystrokes_LeadToTheEntry(string from, string to) => new XfaTyping().Replay(from, to, () => { }).Should().Be(to);
}
