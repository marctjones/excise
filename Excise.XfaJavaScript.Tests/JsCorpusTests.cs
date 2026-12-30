using System.Reflection;
using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.XfaJavaScript;
using Excise.TestSupport;
using Xunit;

namespace Excise.XfaJavaScript.Tests;

/// <summary>
/// #2754: every JavaScript script in the collected XFA forms is either run as
/// stage 1 or refused and named. The library is not connected to the form.
/// </summary>
public class JsCorpusTests
{
    private static readonly string[] Roots = ["test-pdfs/xfa-forms", "test-pdfs/xfa-real"];

    [Fact]
    public void CollectedFormScripts_RunWhenStage1_AndRefuseTheRest()
    {
        var scripts = LoadScripts(out var searched);
        Assert.SkipWhen(scripts.Count == 0, TestRepoLayout.AbsenceReason("XFA forms with JavaScript", searched));

        var ran = 0;
        var refused = 0;
        var failures = new List<string>();

        foreach (var (file, source) in scripts)
        {
            var host = new PermissiveHost();
            var check = JsEngine.Check(source);
            var outcome = JsEngine.Run(source, host);
            if (check.Ran)
            {
                // A library of the form, which this host does not have, or a left-out part that a function reaches.
                if (outcome.Status == JsStatus.Refused)
                    failures.Add($"{file}: stage 1 script refused: {outcome.Reason}");
                else ran++;
            }
            else
            {
                refused++;
                if (outcome.Status != JsStatus.Refused)
                    failures.Add($"{file}: refused script was run");
                if (string.IsNullOrWhiteSpace(outcome.Reason ?? check.Reason))
                    failures.Add($"{file}: refused with no name");
            }
        }

        failures.Should().BeEmpty();
        ran.Should().BeGreaterThan(0, "stage 1 scripts from the collected forms should run");
        refused.Should().BeGreaterThan(0, "scripts outside stage 1 should be refused");
        (ran + refused).Should().Be(scripts.Count);
    }

    [Fact]
    public void OnlyTheEngineReferencesTheLibrary()
    {
        var root = TestRepoLayout.LocalCheckoutRoot;
        Assert.SkipWhen(root == null, TestRepoLayout.AbsenceReason("checkout", "repository root"));
        var offenders = Directory.EnumerateFiles(root!, "*.csproj", SearchOption.AllDirectories)
            .Where(p =>
            {
                var dir = Path.GetFileName(Path.GetDirectoryName(p));
                return dir is not ("Excise.Xfa" or "Excise.XfaJavaScript" or "Excise.XfaJavaScript.Tests")
                       && File.ReadAllText(p).Contains("Excise.XfaJavaScript.csproj", StringComparison.Ordinal);
            })
            .ToList();
        offenders.Should().BeEmpty();
    }

    private static List<(string File, string Source)> LoadScripts(out string[] searched)
    {
        searched = Roots;
        var files = new List<string>();
        foreach (var rel in Roots)
        {
            if (TestRepoLayout.FindDirectory(rel) is not { } dir) continue;
            files.AddRange(Directory.EnumerateFiles(dir, "*.pdf", SearchOption.AllDirectories));
        }

        var packetsType = typeof(Excise.Core.Xfa.XfaForms).Assembly.GetType("Excise.Core.Xfa.XfaPackets")!;
        packetsType.Should().NotBeNull("the reader of XFA packets moved; point this test at it");
        var tryRead = packetsType.GetMethod("TryRead", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
            [typeof(PdfDocument), packetsType.MakeByRefType(), typeof(string).MakeByRefType()]);
        var templateProp = packetsType.GetProperty("Template", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        tryRead.Should().NotBeNull();
        templateProp.Should().NotBeNull();

        var scripts = new List<(string, string)>();
        foreach (var file in files.OrderBy(f => f, StringComparer.Ordinal))
        {
            try
            {
                using var document = PdfDocument.Open(file, new PdfOpenOptions { AllowEncrypted = true, UserPassword = "" });
                object?[] call = [document, null, null];
                if (!(bool)tryRead!.Invoke(null, call)!) continue;
                var template = (XElement)templateProp!.GetValue(call[1])!;
                foreach (var script in template.Descendants().Where(e => e.Name.LocalName == "script"))
                {
                    var type = (string?)script.Attribute("contentType") ?? "";
                    if (!type.Contains("javascript", StringComparison.OrdinalIgnoreCase)
                        && !type.Contains("ecmascript", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var text = script.Value;
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    scripts.Add((Path.GetFileName(file), text));
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A file this reader cannot open contributes no scripts.
            }
        }
        return scripts;
    }

    /// <summary>A stand-in form: every name is an object, every call answers, nothing leaves the process.</summary>
    private sealed class PermissiveHost : IJsHost
    {
        private readonly Node _this = new("this");
        public object? This => _this;

        public bool TryGetGlobal(string name, out object? value)
        {
            value = name is "this" or "$" ? _this : new Node(name);
            return true;
        }
    }

    private sealed class Node(string name) : IJsObject
    {
        private readonly Dictionary<string, object?> _props = new(StringComparer.Ordinal);

        public bool TryGet(string name, out object? value)
        {
            if (name == "length" && _props.TryGetValue("length", out value)) return true;
            if (!_props.TryGetValue(name, out value))
            {
                value = new Node(name);
                _props[name] = value;
            }
            return true;
        }

        public bool TrySet(string name, object? value)
        {
            _props[name] = value;
            return true;
        }

        public bool TryCall(string method, IReadOnlyList<object?> arguments, out object? result)
        {
            result = method is "toString" or "valueOf" ? name : new Node(method);
            return true;
        }

        public bool TryConstruct(IReadOnlyList<object?> arguments, out object? result)
        {
            result = new Node(name);
            return true;
        }
    }
}
