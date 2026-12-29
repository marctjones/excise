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

        // Numbers as text.
        new("'' + 0.1", "string", "0.1"),
        new("'' + (0.1 + 0.2)", "string", "0.30000000000000004"),
        new("'' + 1234.56", "string", "1234.56"),
        new("[1e21, 1e20, 1e-6, 1e-7, 5e-324, -0].join()", "string", "1e+21,100000000000000000000,0.000001,1e-7,5e-324,0"),
        new("(1.005).toFixed(2) + (2.5).toFixed(0) + (-1.5).toFixed(0)", "string", "1.003-2"),
        new("(1234.5).toFixed(2)", "string", "1234.50"),
        new("(-255).toString(16)", "string", "-ff"),

        // Text as numbers.
        new("Number('1,234.50')", "number", "NaN"),
        new("Number('infinity')", "number", "NaN"),
        new("Number(' 0x1F ') + Number('')", "number", "31"),
        new("parseFloat('3.5px') + parseInt('12abc')", "number", "15.5"),
        new("parseInt('99999999999999999999')", "number", "100000000000000000000"),
        new("Math.round(-2.5)", "number", "-2"),
        new("Math.max(1, NaN)", "number", "NaN"),
        new("4294967297 | 0", "number", "1"),

        // Order, scope and control flow.
        new("var n = 0; switch (2) { default: n = 9; break; case 2: n = 4; } n", "number", "4"),
        new("var n = 0; switch (1) { case 1: n++; case 2: n++; break; case 3: n = 9; } n", "number", "2"),
        new("if (false) { var late = 1; } typeof late", "string", "undefined"),
        new("var i = 0, a = [5, 6]; a[i++] += 1; a.join() + i", "string", "6,61"),
        new("var n = 6; n /= 2; var m = 9; m / 3 / n", "number", "1"),
        new("var r = ''; try { missing.x; } catch (e) { r = e.name; } finally { r += '!'; } r", "string", "ReferenceError!"),
        new("var r; try { null.x; } catch (e) { r = e.name; } r", "string", "TypeError"),
        new("var r; try { throw new Error('no'); } catch (e) { r = '' + e; } r", "string", "Error: no"),

        // Objects, arrays and text.
        new("typeof new String('x') + (new String('x') == 'x')", "string", "objecttrue"),
        new("'' + [1, [2, null, undefined], 3]", "string", "1,2,,,3"),
        new("var a = [1]; a.push(a); '' + a", "string", "1,"),
        new("[10, 9, 1].sort().join()", "string", "1,10,9"),
        new("var a = [1, 2, 3, 4]; a.splice(1, 2, 'x').join() + a.join()", "string", "2,31,x,4"),
        new("'abc'.substring(2, 0) + 'abc'.substr(-2, 1) + 'abc'.slice(-1)", "string", "abbc"),
        new("'cost'.replace('cost', '$$5 ($&)')", "string", "$5 (cost)"),
        new("'a,b,c'.split(',', 2).join('|')", "string", "a|b"),
        new("'stra\u00dfe'.toUpperCase()", "string", "STRASSE"),
        new("'\u039f\u03a3 \u03a3'.toLowerCase()", "string", "\u03bf\u03c2 \u03c3"),
        new("null == 0", "bool", "false"),
        new("'b' > 'a' && !('10' > '9')", "bool", "true"),
        new("var \u00e9t\u00e9 = 2; \u00e9t\u00e9", "number", "2"),
        new("<!-- hidden from old browsers\n1 + 1\n--> end", "number", "2"),

        // Loops.
        new("var n = 0; for (var i = 0; i < 5; i++) { if (i == 1) continue; if (i == 4) break; n += i; } n", "number", "5"),
        new("var i = 0; for (;;) { if (++i > 6) break; } i", "number", "7"),
        new("var a = [], i = 3; while (i--) a.push(i); a.join()", "string", "2,1,0"),
        new("var n = 0; do { n++; if (n < 3) continue; } while (n < 3); n", "number", "3"),
        new("var s = ''; for (var i = 0, j = 5; i < j; i++, j--) s += i + ':' + j + ' '; s", "string", "0:5 1:4 2:3 "),
        new("var s = ''; for (var k in {b: 1, 2: 1, a: 1, 1: 1}) s += k; s", "string", "12ba"),
        new("var a = ['x', 'y']; a.name = 'z'; var s = ''; for (var k in a) s += k + '=' + a[k] + ';'; s", "string", "0=x;1=y;name=z;"),
        new("var o = {}; for (o.key in {q: 1}); o.key", "string", "q"),
        new("var n = 0; for (var k in null) n++; for (k in undefined) n++; for (k in 5) n++; n", "number", "0"),
        new("var s = ''; for (var i in 'ab') s += i; s", "string", "01"),
        new("var n = 0; for (var i = 0; i < 3; i++) switch (i) { case 1: continue; default: n += 10; break; } n", "number", "20"),
        new("var n = 0; for (var i = 0; i < 3; i++) { try { if (i == 1) continue; n += 1; } finally { n += 10; } } n", "number", "32"),
        new("var a = [1, 2, 3]; for (var i = 0, n = 0; i < a.length; n += a[i++]); n", "number", "6"),
        new("var i = 9; for (var i; i < 10; i++); i", "number", "10"),
        new("for (var i = 0; i < 3; i++) i * 2", "number", "4"),
        new("var b = ('a' in {a: 1}); for (var i = ('a' in {a: 1}) ? 1 : 0; i < 2; i++); b && i == 2", "bool", "true"),

        // Functions.
        new("function add(a, b) { return a + b; } add(2, 3)", "number", "5"),
        new("early(); function early() { return 1; } early() + 1", "number", "2"),
        new("function f(a, b) { return typeof b; } f(1)", "string", "undefined"),
        new("function f() {} typeof f + typeof f()", "string", "functionundefined"),
        new("function fact(n) { return n < 2 ? 1 : n * fact(n - 1); } fact(10)", "number", "3628800"),
        new("var fib = function me(n) { return n < 2 ? n : me(n - 1) + me(n - 2); }; fib(12)", "number", "144"),
        new("function counter() { var n = 0; return function () { return ++n; }; } var a = counter(), b = counter(); a(); a(); b(); '' + a() + b()", "string", "32"),
        new("var n = 1; function f() { n = 2; var n = 3; return n; } f() + n", "number", "4"),
        new("function f() { made = 7; } f(); made", "number", "7"),
        new("var n = 1; function n() {} typeof n", "string", "number"),
        new("function f() { return typeof g; function g() {} } f()", "string", "function"),
        new("function f(a) { a = 5; return a; } var a = 1; f(2) * 10 + a", "number", "51"),
        new("(function (a) { return a * 2; })(4)", "number", "8"),
        new("var o = {n: 3, get3: function () { return this.n; }}; o.get3() + o['get3']()", "number", "6"),
        new("function f() { for (var i = 0; ; i++) if (i == 4) return i; } f()", "number", "4"),
        new("function f() { for (var k in {a: 1, b: 2}) return k; } f()", "string", "a"),
        new("function f() { switch (1) { case 1: return 'in'; } return 'after'; } f()", "string", "in"),
        new("function f() { try { return 'try'; } finally { 1; } } f()", "string", "try"),
        new("function f() { try { return 'try'; } finally { return 'finally'; } } f()", "string", "finally"),
        new("function f() { while (true) { try { return 1; } finally { break; } } return 2; } f()", "number", "2"),
        new("function g() { return 'g'; } function f() { try { return 'f'; } finally { g(); } } f()", "string", "f"),
        new("function f() { throw 'x'; } var r; try { f(); } catch (e) { r = e + '!'; } r", "string", "x!"),
        new("var e = 1; try { throw 2; } catch (e) { e = 3; var inner = function () { return e; }; } e * 10 + inner()", "number", "13"),
        new("function f() { return\n5; } typeof f()", "string", "undefined"),
        new("function a() { return b(); } function b() { return c; } var c = 'late'; a()", "string", "late"),
        new("function f(a, a) { return a; } f(1, 2)", "number", "2"),
        new("var f = function () { return 1; }; f == f && f !== function () { return 1; }", "bool", "true"),
        new("function f() { return /[/]x/; } 1", "number", "1"),
        new("var a = []; a['x'] = 1; a[0] = 2; a.length + '|' + a.x + '|' + ('x' in a) + '|' + a.hasOwnProperty('x')", "string", "1|1|true|true"),
    ];

    /// <summary>
    /// Language features stage 1 must not implement. Each is refused and named,
    /// and a later implementation that starts running one fails this table.
    /// </summary>
    internal static readonly Refusal[] NotImplemented =
    [
        new("for (var k of [1]) {}", "for of"),
        new("if (true) { function f() {} }", "function inside a block"),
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
        new("var o = {a: 1}; delete o.a;", "delete"),
        new("here: 1", "label"),
        new("var n = 010;", "leading zero"),
        new("try { JSON.parse('{}'); } catch (e) {}", "JSON"),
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
