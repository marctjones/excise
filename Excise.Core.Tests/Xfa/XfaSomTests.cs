using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Core.Xfa;

namespace Excise.Core.Tests.Xfa;

/// <summary>#2888: finding a data node and creating one read a path the same way, and differ only in what they accept.</summary>
public class XfaSomTests
{
    private readonly XElement _datasets = XElement.Parse(
        "<datasets><data><r><a n='1'><b n='2'/><b n='3'><c n='4'/></b></a><a n='5'/></r></data><lists><i n='6'/><i n='7'/></lists></datasets>");

    private XElement Record => _datasets.Element("data")!.Element("r")!;

    [Theory]
    [InlineData("$", "1")]
    [InlineData("b", "2")]
    [InlineData("$.b[1]", "3")]
    [InlineData("#b[*]", "2,3")]
    [InlineData("$record.a[ 1 ]", "5")]
    [InlineData("$data..b[*]", "2,3")]
    [InlineData("$record.a.b[1].*", "4")]
    [InlineData("!lists.i[*]", "6,7")]
    [InlineData("xfa.datasets.lists.i[1]", "7")]
    [InlineData("$recordx", "")]
    [InlineData("$template.b", "")]
    [InlineData("b[1", "")]
    [InlineData("b[n=3]", "")]
    [InlineData("b.", "")]
    public void Evaluate_FindsTheNodes(string path, string found) =>
        string.Join(",", XfaSom.Evaluate(path, Record.Element("a"), Record, Budget()).Select(e => e.Attribute("n")!.Value)).Should().Be(found);

    [Theory]
    [InlineData("$record.new.x", "/data/r/new/x")]
    [InlineData("new[1]", "/data/r/a/new")]
    [InlineData("$data.r.a[2].z", "/data/r/a/z")]
    public void EvaluateOrCreate_CreatesWhatIsMissing(string path, string made)
    {
        var node = Create(path, out var created, out var refusal);
        refusal.Should().BeNull();
        created.Should().BeTrue();
        string.Concat(node!.AncestorsAndSelf().Reverse().Skip(1).Select(e => "/" + e.Name.LocalName)).Should().Be(made);
    }

    [Theory]
    [InlineData("$record..new", "'..'")]
    [InlineData("!lists.new", "does not start at")]
    [InlineData("xfa.datasets.lists.new", "does not start at")]
    [InlineData("$template.new", "does not start at")]
    [InlineData("$recordnew", "not a dotted path")]
    [InlineData("$record", null)]
    [InlineData("new[1", "unclosed index")]
    [InlineData("new[x]", "index '[x]'")]
    [InlineData("$record.9", "not a data node name")]
    [InlineData("new.", "not a data node name")]
    public void EvaluateOrCreate_RefusesWithAReason_AndLeavesTheDataAlone(string path, string? reason)
    {
        var before = _datasets.ToString();
        var node = Create(path, out var created, out var refusal);
        created.Should().BeFalse();
        _datasets.ToString().Should().Be(before);
        if (reason == null)
            node.Should().BeSameAs(Record);
        else
            refusal.Should().Contain(reason);
    }

    private XElement? Create(string path, out bool created, out string? refusal) =>
        XfaSom.EvaluateOrCreate(path, Record.Element("a"), Record, Budget(), (parent, name) =>
        {
            var child = new XElement(name);
            parent.Add(child);
            return child;
        }, out created, out refusal);

    private static XfaBudget Budget() => new(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
}
