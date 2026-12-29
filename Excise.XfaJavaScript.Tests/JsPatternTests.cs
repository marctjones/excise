using System.Text.Json;
using AwesomeAssertions;
using Excise.XfaJavaScript;
using Xunit;

namespace Excise.XfaJavaScript.Tests;

/// <summary>#2878: text patterns give what Node gives, and one that has too many ways to match is stopped.</summary>
public class JsPatternTests
{
    /// <summary>Each is matched against every one of <see cref="Texts"/>, in Excise and in Node.</summary>
    private static readonly string[] Patterns =
    [
        // From the collected forms.
        @"/^[UL]\d{5}[A-Z]{2}\d{4}[A-Z]{3}\d{6}$/", @"/[A-Za-z]{5}\d{4}[A-Za-z]{1}$/", @"/[^0-9]/", @"/^\s+|\s+$/g",
        @"/^([a-zA-Z0-9_\.\-])+\@(([a-zA-Z0-9\-])+\.)+([a-zA-Z0-9])+$/", @"/-|\//", @"/\b\S+\b/g", @"/(\d+)(\d{3})/",
        @"/^([\w-]+(?:\.[\w-]+)*)@((?:[\w-]+\.)*\w[\w-]{0,66})\.([a-z]{2,6}(?:\.[a-z]{2})?)$/i", @"/^\({1}[0-9]{3}\){1}\s?[0-9]{3}[\s-]?[0-9]{4}$/",
        @"/[\(\)\s-]/", @"/\s*((\S+\s*)*)/", @"/((\s*\S+)*)\s*/", @"/\$|\,/g", @"/[0-9\.\/\N\A\/n\a]/", @"/[A-Za-z]\d[A-Za-z] *\d[A-Za-z]\d/",
        // Loops: greedy, lazy, bounded, empty rounds, and groups forgotten in each round.
        "/a*/", "/a*?/", "/a+?b/", "/a{2}/", "/a{2,}/g", "/a{1,2}?/g", "/(a*)*/", "/(a*)+/", "/(?:a|ab)(?:c|bcd)(d*)/", "/(z)((a+)?(b+)?(c))*/",
        "/(a|ab)(c|bcd)*/", "/(?:a?)*?b/", "/(a?){3}/", "/(?:){5}x?/", "/x{0}a/", "/(a{0,2}b){2}/", "/(\\w+?)(\\d*)$/", "/a{,2}/", "/a{/", "/{a}/", "/}/", "/]/",
        // Groups, repeats of a group, and looking ahead.
        @"/(a)(b)?/", @"/(.)\1/", @"/(a\1)/", @"/\1(a)/", @"/(?=(a+))a*b\1/", @"/(?!foo)[a-z]+/g", @"/(.*?)a(?!(a+)b\2c)\2(.*)/", @"/a(?=b)*/", @"/(?=(\w))+a/",
        @"/((a)|(b))*/", @"/(?:(a)|b)*/", @"/(\w)(\w)(\w)?(\w)?\4/", "/()|/", "/a||b/", "/(?:)/g",
        // Classes and characters.
        "/[]/", "/[^]/", "/[^]*/", @"/[\w-a]+/", @"/[a-\d]+/", @"/[-a]+/", @"/[a-]+/", @"/[\]]/", @"/[\b]/", @"/[\s\S]{3}/", @"/[^\W\d]+/g", @"/\x41\u0062/", @"/\x4/", @"/\u12/",
        @"/\101/", @"/\8/", @"/[\1]/", @"/\0/", @"/\cJ/", @"/\c/", @"/[\c]/", @"/\t|\n|\v|\f|\r/", @"/\k\e\-/", @"/\D+/", @"/\W+/", @"/\S+/", "/./g", @"/\//", @"/[/]/",
        // Edges and flags.
        "/^b/m", "/a$/m", "/$/gm", "/^/gm", @"/\Ba/", @"/\b/g", "/ABC/i", "/[A-Z]+/i", "/[^a-z]+/i", @"/\w+/i", "/é/i", "/[à-ý]+/i", "/ß/i", "/[^x]b/i", "/(AB)\\1/i", "/σ/gi", "/K/i", "/ſ/i",
    ];

    private static readonly string[] Texts =
    [
        "", "a", "ab", "aab", "abcd", "aaab", "baaabaac", "zaacbbbcac", "abab", "aba", "xAbC", "ABab", " two  words ", "foobar food", "a\nb\r\nba\u2028b", "x-1/2", "$1,234.50",
        "john.smith@example-site.co.uk", "(416) 555-1234", "K1A 0B1", "U12345AB1234ABC123456", "ABCDE1234F", "a{,2}a{1}]}", "ÉÀéß ẞ\u00A0Σσς", "\u212Ak\u017FsKS", "\t\u0001\b\\c8\0", "a1b22c333", "N/A na", "\\k-e-x4u12",
    ];

    private const string Report = """
        function show(v) { if (v === null) return "null"; if (v === undefined) return "undef"; if (typeof v != "object") return typeof v + ":" + v; var s = "["; for (var i = 0; i < v.length; i++) s += show(v[i]) + "|"; return s + "]" + v.index; }
        function all(re, t) { return [show(t.match(re)), re.lastIndex, show(re.exec(t)), re.lastIndex, re.test(t), re.lastIndex, t.search(re), show(t.split(re)), show(t.split(re, 2)),
            t.replace(re, "<$&|$1|$2|$10|$01|$$|$`|$'|$0|$x|$>"), t.replace(re, function (m, g) { return "{" + m + ":" + g + "}"; }), String(re), re.source].join("\n"); }
        """;

    [Fact]
    public void EachPatternOnEachText_GivesWhatNodeGives()
    {
        JsNodeOracle.Require();
        var texts = JsonSerializer.Serialize(Texts);
        string Script(string pattern) => $"{Report} var texts = {texts}; var out = []; for (var i = 0; i < texts.length; i++) out.push(all({pattern}, texts[i])); out.join('\\n\\n')";
        var node = JsonSerializer.Deserialize<string[]>(JsNodeOracle.EvalJson(
            "[" + string.Join(",\n", Patterns.Select(p => $"(function () {{ {Script(p).Replace("out.join", "return out.join")} }})()")) + "]"))!;

        var wrong = new List<string>();
        for (var i = 0; i < Patterns.Length; i++)
        {
            var outcome = JsEngine.Run(Script(Patterns[i]));
            if (outcome.Value as string == node[i]) continue;
            var ours = (outcome.Value as string ?? outcome.Reason!).Split('\n');
            var theirs = node[i].Split('\n');
            var at = Enumerable.Range(0, Math.Min(ours.Length, theirs.Length)).FirstOrDefault(l => ours[l] != theirs[l]);
            wrong.Add($"{Patterns[i]}: excise {ours[at]} node {theirs[at]}");
        }
        wrong.Should().BeEmpty();
    }

    [Fact]
    public void LettersThatAreTheSameInBothCases_AreThoseOfNode()
    {
        JsNodeOracle.Require();
        // Newer letters differ with the version of Unicode, so only the ones every version has are compared.
        const string compare = """
            var out = []; for (var c = 128; c < 0x530; c++) { var s = String.fromCharCode(c), re = new RegExp(s, "i"), found = ""; for (var d = c - 100 < 0 ? 0 : c - 100; d < c + 100; d++) if (re.test(String.fromCharCode(d))) found += d + ","; out.push(c + ":" + found); } out.join(" ")
            """;
        var outcome = JsEngine.Run(compare, limits: new JsLimits { MaxSteps = 50_000_000, TimeLimit = TimeSpan.FromSeconds(60), MaxRounds = int.MaxValue, MaxTotalStringChars = 100_000_000 });
        outcome.Ran.Should().BeTrue(outcome.Reason);
        outcome.Value.Should().Be(JsonSerializer.Deserialize<string>(JsNodeOracle.EvalJson(compare)));
    }

    [Theory]
    [InlineData("var re = /a/g; re.test('aa'); re.test('aa'); re.lastIndex")]
    [InlineData("var re = /a/g; re.lastIndex = 5; '' + re.test('aa') + re.lastIndex")]
    [InlineData("var re = /a/g; re.lastIndex = 1; 'aba'.replace(re, 'x') + re.lastIndex")]
    [InlineData("var n = 0, m, re = /\\d+/g; while ((m = re.exec('1 22 333')) != null) n += m[0].length * 10 + m.index; n")]
    [InlineData("typeof /a/ + (/a/ == /a/) + (new RegExp('a/b\\n', 'gi')) + new RegExp('') + new RegExp(/x/g).global + RegExp('[/]').source")]
    [InlineData("var r = /a/i; (RegExp(r) === r) + ':' + (new RegExp(r) === r) + r.ignoreCase + r.multiline")]
    [InlineData("var e; try { new RegExp('('); } catch (x) { e = x.name; } e")]
    [InlineData("'a.b.c'.match('.').length + 'a.b'.search('\\\\.')")]
    [InlineData("'2020-01-02'.replace(/(\\d+)-(\\d+)-(\\d+)/, function (all, y, m, d, at, s) { return d + '/' + m + '/' + y + at + s.length; })")]
    [InlineData("'abc'.replace('b', function (m, at) { return m + at; }) + 'abc'.replace('b', '[$&$1]')")]
    [InlineData("function f() { return /x/g; } (f() === f()) + '' + f().test('x') + f().test('x')")]
    [InlineData("var a = 6, g = 2; a /2/ g")]
    [InlineData("'x'.replace(/x/, undefined) + 'x'.replace(/x/, 5) + 'x'.replace()")]
    [InlineData("''.split(/x/).length + '|' + ''.split(/(?:)/).length + '|' + 'abc'.split(/(?:)/).join('-') + '|' + 'a1b2c'.split(/(\\d)/).join('-')")]
    public void PatternsInScripts_GiveWhatNodeGives(string source)
    {
        JsNodeOracle.Require();
        var outcome = JsEngine.Run(source);
        outcome.Ran.Should().BeTrue(outcome.Reason);
        JsonSerializer.Serialize(outcome.Value, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
            .Should().Be(JsNodeOracle.EvalJson(source));
    }

    [Theory]
    [InlineData("/(/")]
    [InlineData("/a)/")]
    [InlineData("/*a/")]
    [InlineData("/a**/")]
    [InlineData("/+/")]
    [InlineData("/{1}/")]
    [InlineData("/a{2,1}/")]
    [InlineData("/[b-a]/")]
    [InlineData("/[a/")]
    [InlineData("/(?a)/")]
    [InlineData("/^*/")]
    [InlineData("/a/gg")]
    [InlineData("/a/x")]
    public void APatternThatIsNone_IsRefusedBeforeTheScriptStarts(string pattern) =>
        JsEngine.Run("var x = 1; x = " + pattern).Status.Should().Be(JsStatus.Refused);

    /// <summary>Each would take Node or .NET longer than anyone waits, or more memory than there is.</summary>
    [Theory]
    [InlineData("/^(a+)+$/.test('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaab')", JsLimit.Time)]
    [InlineData("/^(a|a)*$/.test('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaab')", JsLimit.Time)]
    [InlineData("/^(\\w+\\s?)*$/.test('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa!')", JsLimit.Time)]
    [InlineData("'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaab'.replace(/(a*)*c/g, '')", JsLimit.Time)]
    [InlineData("/(?=(a+)+$)x/.test('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaab')", JsLimit.Time)]
    [InlineData("/(?:){2000000000}/.test('')", JsLimit.Memory)]
    [InlineData("var s = 'ab'; for (var i = 0; i < 18; i++) s += s; /(?:ab)*c/.test(s)", JsLimit.Time)]
    [InlineData("var s = 'x'; for (var i = 0; i < 16; i++) s += s; s.replace(/x/g, s)", JsLimit.Memory)]
    [InlineData("var s = 'x'; for (var i = 0; i < 18; i++) s += s; s.split(/(?:)/)", JsLimit.Memory)]
    public void APatternWithoutEnd_IsStopped_AndCannotBeCaught(string source, JsLimit limit)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var outcome = JsEngine.Run("try { " + source + " } catch (e) { 'caught' }");
        outcome.Status.Should().Be(JsStatus.Stopped, outcome.Value as string);
        outcome.Limit.Should().Be(limit, outcome.Reason);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void AStopRequest_EndsAMatch()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        JsEngine.Run("/^(a+)+$/.test('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaab')", limits: new JsLimits { MaxSteps = long.MaxValue, TimeLimit = TimeSpan.FromSeconds(60) },
            cancellation: stop.Token).Reason.Should().Be("cancelled");
    }

    [Fact]
    public void AnOrdinaryPatternOnALongText_IsNotStopped()
    {
        var outcome = JsEngine.Run("var s = 'word 12, '; for (var i = 0; i < 12; i++) s += s; s.replace(/\\d+/g, '#').length + ':' + /^[\\w ,]*$/.test(s) + s.match(/(?:\\w+\\W+)*/)[0].length");
        outcome.Ran.Should().BeTrue(outcome.Reason);
        outcome.Value.Should().Be("32768:true36864");
    }

    [Fact]
    public void ALoopOverAPatternsPlace_IsStoppedOnlyWhenThatRepeats()
    {
        JsEngine.Run("var re = /a/g; while (true) re.test('aaa');").Limit.Should().Be(JsLimit.Repeats);
        JsEngine.Run("var s = 'a'; for (var i = 0; i < 12; i++) s += s; var re = /a/g; while (re.test(s)) {} 'done'").Value.Should().Be("done");
    }
}
