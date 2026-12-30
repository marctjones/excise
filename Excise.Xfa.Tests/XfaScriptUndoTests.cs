using AwesomeAssertions;
using Excise.Core.Xfa;
using static Excise.Core.Tests.Xfa.XfaButtonTests;
using static Excise.Core.Tests.Xfa.XfaJavaScriptTests;

namespace Excise.Core.Tests.Xfa;

/// <summary>A script that fails leaves nothing behind, whatever it changed: the scripts after it find the form as it was before.</summary>
public class XfaScriptUndoTests
{
    /// <summary>What excise keeps for a script but doesn't show. A script that reads one nothing has set is ended.</summary>
    [Theory]
    [InlineData("border.fill.color.value")]
    [InlineData("border.presence")]
    [InlineData("fillColor")]
    [InlineData("mandatoryMessage")]
    public void WhatThePageDoesNotShow_IsTakenBack(string property)
    {
        const string read = "this.rawValue = String(A.PROPERTY);";
        using (var kept = Form(TextField("A", 1, On("initialize", $"A.{property} = '0,0,255';"))
            + TextField("B", 2, On("initialize", read.Replace("PROPERTY", property)))))
        {
            Problems(kept).Should().BeEmpty();
            Value(kept, "B").Should().Be("0,0,255");
        }

        using var failed = Form(TextField("A", 1, On("initialize", $"A.{property} = '0,0,255'; A.nothing.there();"))
            + TextField("B", 2, On("initialize", read.Replace("PROPERTY", property))));
        Value(failed, "B").Should().BeEmpty("the script that set it was undone");
    }

    /// <summary>The value an earlier script gave comes back, not just nothing.</summary>
    [Fact]
    public void WhatThePageDoesNotShow_IsAgainWhatTheScriptBeforeSet()
    {
        using var document = Form(TextField("A", 1, On("initialize", "A.fillColor = '1,1,1';"))
            + TextField("B", 2, On("initialize", "A.fillColor = '2,2,2'; A.fillColor = '3,3,3'; A.nothing.there();"))
            + TextField("C", 3, On("initialize", "this.rawValue = A.fillColor;")));
        Value(document, "C").Should().Be("1,1,1");
    }

    [Theory]
    [InlineData("A.rawValue = 'changed';", "A.rawValue")]
    [InlineData("A.presence = 'hidden';", "A.presence")]
    [InlineData("A.access = 'readOnly';", "A.access")]
    [InlineData("A.mandatory = 'error';", "A.mandatory")]
    [InlineData("A.fontColor = '0,0,255';", "A.fontColor")]
    [InlineData("A.caption.value.text.value = 'changed';", "A.caption.value.text.value")]
    [InlineData("A.assist.toolTip.value = 'changed';", "A.assist.toolTip.value")]
    [InlineData("A.mine = 'changed';", "String(A.mine)")]
    [InlineData("L.addItem('changed');", "L.length")]
    public void EveryPropertyOfAnObject_IsTakenBack(string write, string read)
    {
        const string caption = "<caption reserve=\"30mm\"><value><text>Name</text></value></caption>";
        string Read(string source)
        {
            using var document = Form(TextField("A", 1, caption + On("initialize", source))
                + Field("L", 2, "<ui><choiceList/></ui>", "<items><text>Ohio</text></items>")
                + TextField("R", 3, On("initialize", $"this.rawValue = 'x' + {read};")), "<A>kept</A>");
            var value = Value(document, "R");
            value.Should().StartWith("x");
            return value;
        }

        var before = Read($"if (A.name == '') {{ {write} }}");
        Read(write).Should().NotBe(before, "the script that finishes changes it");
        Read(write + " A.nothing.there();").Should().Be(before);
    }

    /// <summary>What a file says a script set is read back only as far as excise writes it: the file may be anyone's.</summary>
    [Theory]
    [InlineData("form1[0].A[0]", "hidden", true)]
    [InlineData("form1[0].A[0]", "gone", false)]
    [InlineData("form1[0].A[0]@access", "readOnly", true)]
    [InlineData("form1[0].A[0]@access", "hidden", false)]
    [InlineData("form1[0].A[0]@filled", "1", true)]
    [InlineData("form1[0].A[0]@own", "hidden", false)]
    [InlineData("form1[0].A[0]@other", "hidden", false)]
    public void AnEntryOfAFile_IsCheckedAgainstTheProperty(string key, string value, bool valid) =>
        XfaScriptState.IsValid(key, value).Should().Be(valid);
}
