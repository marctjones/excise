using System.Diagnostics;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Xfa;
using Excise.TestSupport;
using static Excise.Core.Tests.Xfa.XfaJavaScriptTests;

namespace Excise.Core.Tests.Xfa;

/// <summary>
/// #2754: a change to a dynamic XFA form worked out on a copy (<see cref="XfaFormWork"/>): the same result as on
/// the document, nothing in the document before it is applied, and an end to scripts that take too long.
/// </summary>
public class XfaFormWorkTests
{
    private const string Rows = "<subform name=\"Row\" layout=\"tb\"><occur min=\"1\" max=\"5\" initial=\"1\"/>"
        + "<field name=\"Item\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui></field></subform>";

    /// <summary>Two calculations that set each other off without end.</summary>
    private static readonly string Chain =
        TextField("X", 8, Calculate("if (A.rawValue == 'go') { Y.rawValue = Y.rawValue + 'x'; }"))
        + TextField("Y", 9, Calculate("if (A.rawValue == 'go') { X.rawValue = X.rawValue + 'y'; }"));

    private static XfaFillChange? Do(XfaFormWork work, CancellationToken stop = default)
    {
        work.Run(stop, TestContext.Current.CancellationToken);
        return work.Apply();
    }

    [Fact]
    public void AFill_GivesWhatItGivesOnTheDocument()
    {
        var pdf = Pdf(TextField("A", 1, On("exit", "B.rawValue = this.rawValue + '!'; xfa.host.messageBox('Hi');")) + TextField("B", 2)
            + TextField("C", 3, Calculate("B.rawValue + '?'")), "<B>old</B>");
        using var direct = Open(pdf, out _);
        using var worked = Open(pdf, out _);
        Set(direct, "A", "x");

        var work = XfaFormWork.Fill(worked, Path("A"), "x");
        var untouched = worked.SaveToBytes().Length;
        work.Run(default, TestContext.Current.CancellationToken);
        Stored(worked, "A").Should().BeEmpty("the document changes only when the work is applied");
        worked.SaveToBytes().Length.Should().Be(untouched);
        var change = work.Apply();

        foreach (var name in new[] { "A", "B", "C" })
        {
            Value(worked, name).Should().Be(Value(direct, name)).And.NotBeEmpty();
            Stored(worked, name).Should().Be(Stored(direct, name));
            worked.GetAcroForm()!.FindField(Path(name))!.Value.Should().Be(direct.GetAcroForm()!.FindField(Path(name))!.Value);
        }
        worked.XfaFillSession!.TakeNewMessages().Should().Equal("Hi");
        worked.XfaFillSession.LastChange.Should().BeSameAs(change);

        Do(XfaFormWork.Restore(worked, change!.Before));
        (Value(worked, "A"), Value(worked, "B"), Value(worked, "C")).Should().Be(("", "old", "old?"));
        Do(XfaFormWork.Restore(worked, change.After));
        (Value(worked, "A"), Value(worked, "B"), Value(worked, "C")).Should().Be(("x", "x!", "x!?"));
    }

    [Fact]
    public void AFormWithoutData_GetsItsDataPacket()
    {
        using var document = Open(XfaTestForms.BuildPdf(XfaTestForms.Template(TextField("A", 1), layout: "position"), null), out _);
        Do(XfaFormWork.Fill(document, Path("A"), "x"));
        Stored(document, "A").Should().Be("x");
        using var reopened = Open(document.SaveToBytes(), out _);
        Value(reopened, "A").Should().Be("x");
    }

    [Fact]
    public void ARow_IsAddedAndRemoved()
    {
        using var document = Open(XfaTestForms.BuildPdf(XfaTestForms.Template(Rows), XfaTestForms.Data("")), out _);
        Do(XfaFormWork.ChangeRow(document, "form1.Row", add: true));
        XfaDynamicFill.RepeatingSections(document).Single().Count.Should().Be(2);
        Do(XfaFormWork.ChangeRow(document, "form1.Row[1]", add: false));
        XfaDynamicFill.RepeatingSections(document).Single().Count.Should().Be(1);
    }

    [Fact]
    public void WorkOnAFormThatChangedMeanwhile_IsNotApplied()
    {
        using var document = Form(TextField("A", 1) + TextField("B", 2));
        var work = XfaFormWork.Fill(document, Path("A"), "x");
        work.Run(default, TestContext.Current.CancellationToken);
        Set(document, "B", "meanwhile");
        work.Apply().Should().BeNull();
        (Stored(document, "A"), Stored(document, "B")).Should().Be(("", "meanwhile"));
    }

    [Fact]
    public void AValueTheFieldDoesNotTake_Throws_AndChangesNothing()
    {
        using var document = Form(TextField("A", 1));
        var check = () => XfaDynamicFill.Check(document.XfaFillSession!, Path("A"), "two\nlines");
        check.Should().Throw<ArgumentException>();
        var work = () => Do(XfaFormWork.Fill(document, Path("A"), "two\nlines"));
        work.Should().Throw<ArgumentException>();
        Stored(document, "A").Should().BeEmpty();
    }

    // ------------------------------------------------------------ scripts written to misbehave

    [Fact]
    public void CalculationsThatSetEachOtherOff_EndAfterAFewPasses_AndAreReported()
    {
        using var document = Form(TextField("A", 1) + Chain);
        Do(XfaFormWork.Fill(document, Path("A"), "go"));
        Stored(document, "A").Should().Be("go");
        document.XfaFillSession!.CalculationProblems.Should().ContainSingle().Which.Should().Contain("still changing");
    }

    [Fact]
    public void CalculationsThatGoRoundInACircle_AreStoppedWhenTheirValuesRepeat()
    {
        using var document = Form(TextField("A", 1)
            + TextField("X", 2, Calculate("if (A.rawValue == 'go') { Y.rawValue = Y.rawValue == '1' ? '2' : '1'; }"))
            + TextField("Y", 3));
        Do(XfaFormWork.Fill(document, Path("A"), "go"));
        document.XfaFillSession!.CalculationProblems.Should().ContainSingle().Which.Should().Contain("circle").And.Contain("'Y'");
    }

    [Fact]
    public void ManySlowScripts_ShareOneLimit_AndTheFormKeepsTheResultsFromBefore()
    {
        // Each of them stays under the limits of a single script.
        const string slow = "if (A.rawValue == 'go') { var s = ''; " + "s = s + 'aaaaaaaaaaaaaaaaaaaaaaaa'; s = s + s; s = s + s; s = s + s; s = s + s; s = s + s; s = s + s; s = s + s; s = s + s; s = s + s; s = s + s; s.split('a').join('b').split('b').join('a').length } else { 'ready' }";
        var fields = string.Concat(Enumerable.Range(0, 1500).Select(i => TextField($"F{i}", 3, Calculate(slow))));
        using var document = Form(TextField("A", 1, On("exit", "B.rawValue = 'from a script'")) + TextField("B", 2) + fields);
        Value(document, "F1499").Should().Be("ready");

        var work = XfaFormWork.Fill(document, Path("A"), "go");
        var clock = Stopwatch.StartNew();
        work.Run(default, TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper?.WriteLine($"{clock.Elapsed}: {work.ScriptsEnded}");
        if (work.ScriptsEnded == null)
            return;   // a machine fast enough to finish them all
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20));
        work.Apply().Should().NotBeNull();
        Stored(document, "A").Should().Be("go");
        Stored(document, "B").Should().BeEmpty("what the scripts changed is dropped as a whole");
        Value(document, "F0").Should().Be("ready");
        document.XfaFillSession!.CalculationProblems.Should().ContainSingle().Which.Should().Contain("out of date");
    }

    [Fact]
    public void Stopping_KeepsTheEntryAndTheResultsFromBefore_AndTheNextEntryRunsTheScriptsAgain()
    {
        using var document = Form(
            TextField("A", 1, On("exit", "B.rawValue = 'from a script'")) + TextField("B", 2)
            + TextField("C", 3, On("initialize", "this.presence = 'hidden'")) + TextField("Copy", 4, Calculate("'copy of ' + A.rawValue")),
            "<A>one</A>");
        Value(document, "Copy").Should().Be("copy of one");

        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        var work = XfaFormWork.Fill(document, Path("A"), "two");
        Do(work, stopped.Token).Should().NotBeNull();
        work.ScriptsEnded.Should().Contain("stopped");
        (Stored(document, "A"), Stored(document, "B"), Value(document, "Copy")).Should().Be(("two", "", "copy of one"));
        document.XfaFillSession!.Find(Path("C"))!.Presence.Should().Be("hidden");
        document.XfaFillSession.TakeNewScriptProblems().Should().ContainSingle().Which.Should().Contain("out of date");

        Do(XfaFormWork.Fill(document, Path("A"), "three"));
        (Stored(document, "B"), Value(document, "Copy")).Should().Be(("from a script", "copy of three"));
        document.XfaFillSession.CalculationProblems.Should().BeEmpty();
    }

    [Fact]
    public void Closing_EndsTheWork()
    {
        using var document = Form(TextField("A", 1, On("exit", "B.rawValue = 1")) + TextField("B", 2));
        using var closed = new CancellationTokenSource();
        closed.Cancel();
        var act = () => XfaFormWork.Fill(document, Path("A"), "x").Run(default, closed.Token);
        act.Should().Throw<OperationCanceledException>();
        Stored(document, "A").Should().BeEmpty();
    }

    [Theory]
    [InlineData("var s = 'xxxxxxxxxx'; " + Doubled + Doubled + Doubled + Doubled + Doubled)]
    [InlineData("var a = [1,2,3,4,5,6,7,8,9,10]; " + Joined + Joined + Joined + Joined + Joined)]
    public void AGrowingStringOrArray_ReachesALimit_AndIsUndone(string source)
    {
        using var document = Form(TextField("A", 1, On("exit", "B.rawValue = 'written'; " + source)) + TextField("B", 2));
        Do(XfaFormWork.Fill(document, Path("A"), "x"));
        (Stored(document, "A"), Stored(document, "B")).Should().Be(("x", ""));
        document.XfaFillSession!.TakeNewScriptProblems().Should().ContainSingle();
    }

    private const string Doubled = "s = s + s; s = s + s; s = s + s; s = s + s; s = s + s; ";
    private const string Joined = "a = a.concat(a); a = a.concat(a); a = a.concat(a); a = a.concat(a); ";
}
