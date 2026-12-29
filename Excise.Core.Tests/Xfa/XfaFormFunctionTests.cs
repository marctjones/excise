using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Xfa;
using static Excise.Core.Tests.Xfa.XfaJavaScriptTests;

namespace Excise.Core.Tests.Xfa;

/// <summary>#2878: loops, and the functions and variables a form keeps in its <c>variables</c>, for all its scripts.</summary>
public class XfaFormFunctionTests
{
    private static string Library(string name, string source) =>
        "<variables>" + Js(source).Replace("<script ", $"<script name=\"{name}\" ") + "</variables>";

    private static IReadOnlyList<string> Problems(PdfDocument document) => document.XfaFillSession!.Notes;

    [Fact]
    public void TheFormsOwnFunctions_WorkOnTheFormsObjects()
    {
        using var document = Form(
            Library("Utils", """
                var suffix = " EUR";
                function show(node, on) { node.presence = on ? "visible" : "hidden"; }
                function total() { var sum = 0; for (var i = 1; i <= 3; i++) sum += Number(xfa.resolveNode("form1.P" + i).rawValue); return sum + suffix; }
                function first() { return P1.rawValue; }
                function name(path) { return resolveNode(path).name; }
                """)
            + TextField("P1", 1) + TextField("P2", 2) + TextField("P3", 3)
            + TextField("Total", 4, Calculate("Utils.total()"))
            + TextField("Ask", 5, On("exit", "Utils.show(Extra, this.rawValue == 'yes'); form1.Utils.show(P3, false);"))
            + TextField("Extra", 6) + TextField("Copy", 7, Calculate("Utils.first()")) + TextField("Who", 8, Calculate("Utils.name('this')")),
            "<P1>1</P1><P2>2</P2><P3>3</P3>");

        Value(document, "Total").Should().Be("6 EUR");
        Value(document, "Copy").Should().Be("1", "a name in a library is looked for from where the library is");
        Set(document, "Ask", "no");
        Value(document, "Who").Should().Be("Who", "\"this\" is the object whose script calls");
        document.XfaFillSession!.Find(Path("Extra"))!.Presence.Should().Be("hidden");
        Set(document, "P2", "5");
        Value(document, "Total").Should().Be("9 EUR");
    }

    [Fact]
    public void WhatAScriptLeavesInALibrary_IsThereForLaterEntries_AndUndoTakesItBack()
    {
        using var document = Form(
            Library("State", "var count = 0; var opened = 'no';")
            + TextField("Open", 1, On("initialize", "State.count = 0; State.opened = 'yes';"))
            + TextField("A", 2, On("exit", "State.count++; B.rawValue = State.opened + State.count;"))
            + TextField("B", 3));

        Set(document, "A", "x");
        Value(document, "B").Should().Be("yes1");
        var before = XfaDynamicFill.CaptureData(document);
        Set(document, "A", "y");
        Value(document, "B").Should().Be("yes2", "the opening scripts run again in every layout, and do not reset it");

        using var stop = new CancellationTokenSource();
        var undo = XfaFormWork.Restore(document, before);
        undo.Run(stop.Token, stop.Token);
        undo.Apply().Should().NotBeNull();
        Set(document, "A", "z");
        Value(document, "B").Should().Be("yes2");
    }

    [Fact]
    public void AFormsOwnScriptOrField_CalledDate_IsFoundByItsName_AndNewDateStillWorks()
    {
        using var own = Form(Library("Date", "function check(v) { return v + new Date(2020, 0, 1).getFullYear(); }") + TextField("A", 1, Calculate("Date.check('in ')")));
        Value(own, "A").Should().Be("in 2020");
        using var field = Form(TextField("Date", 1) + TextField("A", 2, Calculate("Date.rawValue + new Date(2020, 0, 1).getFullYear()")), "<Date>in </Date>");
        Value(field, "A").Should().Be("in 2020");
    }

    [Fact]
    public void ALibraryThatDoesNotRun_IsNamedByTheScriptThatUsesIt()
    {
        using var document = Open(Pdf(Library("Dates", "function year() { return new Date(2020, 1, 1).toLocaleDateString(); } function one() { return 1; }")
            + TextField("Year", 1, Calculate("Dates.year()")) + TextField("One", 2, Calculate("Dates.one()"))), out var result);
        result.ScriptFailures.Should().ContainSingle().Which.Should().Contain("'Year'").And.Contain("toLocaleDateString");
        Value(document, "One").Should().Be("1");
    }

    [Theory]
    [InlineData("while (true) { B.rawValue = 'a'; B.rawValue = 'b'; }", "repeats itself")]
    [InlineData("while (true) xfa.host.messageBox('again');", "repeats itself")]
    [InlineData("for (var i = 0; ; i++) { }", "too many rounds")]
    [InlineData("function f() { f(); }  f();", "too many rounds")]
    [InlineData("var s = 'x'; for (;;) s += s;", "too much memory")]
    [InlineData("/^(a+)+$/.test('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaab');", "taking too long")]
    [InlineData("for (;;) for (var i = 0; i < 90000; i++) B.rawValue = i;", "taking too long")]
    public void AScriptThatNeverEnds_IsUndone_AndThePersonIsToldWhy(string source, string why)
    {
        using var document = Form(TextField("A", 1, On("exit", "B.rawValue = 'changed'; " + source)) + TextField("B", 2), "<B>kept</B>");
        Set(document, "A", "mine");
        Stored(document, "A").Should().Be("mine");
        Stored(document, "B").Should().Be("kept");
        Problems(document).Should().Contain(p => p.Contains("exit on 'A'") && p.Contains(why));
    }

    [Fact]
    public void ALoopOverTheFormThatEnds_IsNotStopped()
    {
        using var document = Form(TextField("A", 1, On("exit", """
            for (var i = 0; i < 3000; i++) { B.presence = i % 2 ? "visible" : "hidden"; }
            for (var j = 0; B.rawValue != "xxxxx"; j++) B.rawValue = (B.rawValue || "") + "x";
            """)) + TextField("B", 2));
        Set(document, "A", "go");
        Value(document, "B").Should().Be("xxxxx", string.Join("; ", Problems(document)));
    }
}
