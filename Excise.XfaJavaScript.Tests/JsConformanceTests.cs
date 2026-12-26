using System.Globalization;
using System.Text.Json;
using AwesomeAssertions;
using Excise.XfaJavaScript;
using Xunit;

namespace Excise.XfaJavaScript.Tests;

/// <summary>
/// Stage 1 conformance (#2754): each implemented script produces the JavaScript
/// value, and that value matches Node.
/// </summary>
public class JsConformanceTests
{
    public static TheoryData<string, string, string> Stage1Rows()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var row in JsSuite.Stage1)
            data.Add(row.Source, row.Kind, row.Expected);
        return data;
    }

    [Theory]
    [MemberData(nameof(Stage1Rows))]
    public void Stage1Script_ProducesTheJavaScriptValue(string source, string kind, string expected)
    {
        var outcome = JsEngine.Run(source);
        outcome.Ran.Should().BeTrue(outcome.Reason);
        Matches(outcome.Value, kind, expected);
    }

    [Theory]
    [MemberData(nameof(Stage1Rows))]
    public void Stage1Script_MatchesNode(string source, string kind, string expected)
    {
        JsNodeOracle.Require();
        var node = JsNodeOracle.EvalJson(source);
        NodeMatches(node, kind, expected);

        var outcome = JsEngine.Run(source);
        outcome.Ran.Should().BeTrue(outcome.Reason);
        Matches(outcome.Value, kind, expected);
    }

    [Fact]
    public void TheConformanceTable_IsNotEmpty()
    {
        JsSuite.Stage1.Should().NotBeEmpty();
        JsSuite.Stage1.Select(r => r.Source).Should().OnlyHaveUniqueItems();
    }

    private static void Matches(object? value, string kind, string expected)
    {
        switch (kind)
        {
            case "number":
                value.Should().BeOfType<double>();
                ((double)value!).Should().Be(double.Parse(expected, CultureInfo.InvariantCulture));
                break;
            case "bool":
                value.Should().Be(expected == "true");
                break;
            case "string":
                value.Should().Be(expected);
                break;
            case "null":
                value.Should().BeNull();
                break;
            default:
                throw new InvalidOperationException($"Unknown kind {kind}");
        }
    }

    private static void NodeMatches(string json, string kind, string expected)
    {
        switch (kind)
        {
            case "number":
                (json == "NaN" ? double.NaN : JsonSerializer.Deserialize<double>(json)).Should().Be(double.Parse(expected, CultureInfo.InvariantCulture));
                break;
            case "bool":
                JsonSerializer.Deserialize<bool>(json).Should().Be(expected == "true");
                break;
            case "string":
                JsonSerializer.Deserialize<string>(json).Should().Be(expected);
                break;
            case "null":
                json.Should().Be("null");
                break;
        }
    }
}
