namespace Excise.XfaJavaScript.Tests;

/// <summary>Tables for the stage 1 conformance suite and the not-implemented check suite.</summary>
internal static class JsSuite
{
    internal readonly record struct Case(string Source, string Kind, string Expected);

    internal readonly record struct Refusal(string Source, string Name);

    /// <summary>Stage 1 scripts and the JavaScript value they must produce.</summary>
    internal static readonly Case[] Stage1 =
    [
        new("1 + 2 * 3", "number", "7"),
        new("(1 + 2) * 3", "number", "9"),
        new("10 / 4", "number", "2.5"),
        new("10 % 3", "number", "1"),
        new("2 < 3", "bool", "true"),
        new("2 > 3", "bool", "false"),
        new("'a' + 'b'", "string", "ab"),
        new("1 == '1'", "bool", "true"),
        new("1 === '1'", "bool", "false"),
        new("true && false", "bool", "false"),
        new("0 || 4", "number", "4"),
        new("1 ? 2 : 3", "number", "2"),
        new("var n = 1; if (n == 1) n += 2; else n = 0; n", "number", "3"),
        new("var n = 0; switch (2) { case 1: n = 1; break; case 2: n = 4; break; default: n = 9; } n", "number", "4"),
        new("var n = 0; try { n = 1; throw 2; } catch (e) { n = e; } n", "number", "2"),
        new("'abC'.toUpperCase()", "string", "ABC"),
        new("'  x  '.trim()", "string", "x"),
        new("'abcd'.substring(1, 3)", "string", "bc"),
        new("'a,b,c'.split(',').length", "number", "3"),
        new("'8.1.3'.replace('.', '')", "string", "81.3"),
        new("String.fromCharCode(65, 66)", "string", "AB"),
        new("Math.max(1, 4, 2)", "number", "4"),
        new("Math.min(1, 4, 2)", "number", "1"),
        new("parseInt('42', 10)", "number", "42"),
        new("typeof 'x'", "string", "string"),
        new("typeof 1", "string", "number"),
        new("[1, 2, 3][1]", "number", "2"),
        new("({a: 4}).a", "number", "4"),
        new("var n = 1; n++; n", "number", "2"),
        new("'function for Date /abc/'", "string", "function for Date /abc/"),
        new("// function for while Date\n1+1", "number", "2"),
    ];

    /// <summary>
    /// Language features stage 1 must not implement. Each is refused and named,
    /// and a later implementation that starts running one fails this table.
    /// </summary>
    internal static readonly Refusal[] NotImplemented =
    [
        new("for (var i = 0; i < 1; i++) {}", "loop"),
        new("for (var k in {a: 1}) {}", "loop"),
        new("for (var k of [1]) {}", "loop"),
        new("while (false) {}", "loop"),
        new("do {} while (false);", "loop"),
        new("continue;", "loop"),
        new("function f() { return 1; }", "function"),
        new("var f = function () { return 1; };", "function"),
        new("(function () { return 1; })()", "function"),
        new("var f = () => 1;", "function"),
        new("x => x", "function"),
        new("eval('1+1')", "function"),
        new("Function('return 1')", "function"),
        new("new Function('return 1')", "function"),
        new("var r = /abc/;", "pattern"),
        new("var r = /abc/g;", "pattern"),
        new("new RegExp('a')", "pattern"),
        new("'a'.match('a')", "pattern"),
        new("'a'.search('a')", "pattern"),
        new("'a'.replace(/a/, 'b')", "pattern"),
        new("new Date()", "date"),
        new("Date.now()", "date"),
        new("Date()", "date"),
        new("class A {}", "class"),
        new("with ({}) {}", "with"),
        new("return 1;", "return"),
        new("`hi`", "template literal"),
        new("1 instanceof Object", "instanceof"),
        new("debugger;", "debugger"),
        new("let n = 1;", "let"),
        new("const n = 1;", "const"),
    ];

    /// <summary>Names that would reach a file, the network or the computer. The library provides none of them.</summary>
    internal static readonly string[] OutsideReach =
    [
        "fetch('http://example.invalid')",
        "XMLHttpRequest",
        "console.log(1)",
        "setTimeout(1)",
        "setInterval(1)",
        "require('fs')",
        "process.exit()",
        "globalThis",
        "window",
        "document",
        "readFile('x')",
        "getURL('x')",
        "app.launchURL('http://example.invalid')",
        "xfa.host.gotoURL('http://example.invalid')",
    ];
}
