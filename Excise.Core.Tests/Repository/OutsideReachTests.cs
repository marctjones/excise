using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Excise.Core.Tests.Repository;

/// <summary>
/// Excise is safe against most unsafe PDF features because it has no code for them. This lists the
/// few files that can reach outside a document, so new code that starts a program, opens a link,
/// uses the network or runs a script fails here and has to be argued for.
/// <c>Xfa/FormCalcContainmentTests</c> does the same for who may run FormCalc.
/// </summary>
/// <remarks>
/// It reads Excise's own source, so it does not see what a library or the operating system does with
/// what Excise hands it.
/// </remarks>
public class OutsideReachTests
{
    private static readonly string[] ShippingProjects =
    [
        "Excise.Android", "Excise.App", "Excise.Avalonia", "Excise.Cli", "Excise.Core", "Excise.Desktop",
        "Excise.XfaJavaScript", "Excise.LibJpeg", "Excise.Native", "Excise.Pages", "Excise.Redaction", "Excise.Rendering", "Excise.Formats",
        "Excise.Commands", "Excise.Signatures", "Excise.Interchange", "Excise.Validation", "Excise.Authoring",
        "Excise.Assembly", "Excise.HiddenContent", "Excise.Unredact", "Excise.Safety",
        "Excise.Objects", "Excise.Fonts", "Excise.Content", "Excise.Xfa",
        "Excise.Drawing", "Excise.Annotations", "Excise.Forms", "Excise.Attachments",
    ];

    /// <summary>Tests, samples and development tools, which users do not get.</summary>
    private static readonly string[] OtherProjects =
    [
        "Excise.Avalonia.Sample", "Excise.Benchmarks", "Excise.Fuzz", "Excise.ReferenceTools", "Excise.TestSupport",
    ];

    /// <param name="What">What the code could do.</param>
    /// <param name="Pattern">How it looks in C#.</param>
    /// <param name="Allowed">The only files that may, each for the reason beside it.</param>
    private sealed record Reach(string What, string Pattern, params string[] Allowed);

    private static readonly Reach[] Reaches =
    [
        new("starts a program",
            @"\bProcessStartInfo\b|\bProcess\.Start\(|\bposix_spawnp?\b|\bexecvp?e?\b|\bShellExecute(Ex)?[AW]?\b|\bCreateProcess[AW]?\b|\bNSWorkspace\b|\bNSTask\b",
            "Excise.Desktop/Workspace/MacFileManager.cs", // shows the open document in Finder
            "Excise.Desktop/Workspace/LinuxFileManager.cs", // xdg-open, where no file manager answers
            "Excise.Desktop/Services/Printing/CupsProcessRunner.cs"), // lp and lpstat, for printing on Linux
        new("opens a link or file with the system",
            @"\bILauncher\b|\bLaunch(Uri|File|FileInfo|DirectoryInfo)Async\b|\bLauncher\b|\bopenURL",
            "Excise.App/Services/UrlOpener.cs", // http, https and mailto only
            "Excise.App/Views/AboutWindow.axaml.cs"), // passes its window's launcher to UrlOpener
        new("asks for a link to be opened",
            @"\bUrlOpener\.Open",
            "Excise.App/ViewModels/AssistantPaneViewModel.cs", // the provider's page about data, from its button
            "Excise.App/ViewModels/AssistantPreferencesViewModel.cs", // the provider's own pages, from their buttons
            "Excise.App/ViewModels/LinkActions.cs", // after the user agrees
            "Excise.App/Views/AboutWindow.axaml.cs"), // Excise's own links
        new("uses the network",
            @"\bSystem\.Net\.(Http|Sockets|WebSockets|Mail|NetworkInformation|Security|Quic)\b|\b(HttpClient|WebClient|HttpWebRequest|WebRequest|TcpClient|TcpListener|UdpClient|Socket|Dns|SmtpClient|NSURLSession|NSURLConnection|WebView)\b",
            "Excise.Desktop/Services/Assistant/MessagesApiModel.cs"), // the assistant, once the user sets it up and asks it something
        new("talks to another process",
            @"\bNamedPipe(Client|Server)Stream\b|\bDBusConnection\b",
            "Excise.Desktop/Workspace/LinuxFileManager.cs", // shows the open document in its folder
            "Excise.Desktop/Services/Printing/LinuxPrintPortal.cs", // the desktop's print dialog
            "Excise.App/Workspace/SingleInstanceChannel.cs", // the running Excise, on this computer
            "Excise.App/Workspace/ForegroundHandoff.cs",
            "Excise.Desktop/Services/Assistant/LinuxSecretService.cs"), // the desktop's keyring, for the assistant's API key
        new("runs a script or loads code",
            @"\b(Jint|ClearScript|JavaScriptCore|JSContext|CSharpScript|DynamicMethod)\b|\bMicrosoft\.CodeAnalysis\b|\bReflection\.Emit\b|\bAssembly\.Load"),
    ];

    /// <summary>These may be used anywhere, but only with the setting that keeps them off the network and out of other files.</summary>
    private static readonly (string What, string Use, string Setting)[] Guarded =
    [
        ("checks a certificate without turning off downloads", @"\bnew X509Chain\(", @"\bDisableCertificateDownloads = true\b"),
        ("reads XML without limiting its DTD", @"\bXmlReader\.Create\(", @"\bDtdProcessing\.(Prohibit|Ignore)\b"),
        ("reads XML with a reader that has no DTD setting", @"\b(XmlDocument|XmlTextReader|XPathDocument|XmlUrlResolver)\b|\bX(Document|Element)\.Parse\(", @"(?!)"),
    ];

    /// <summary>A string or a comment, whichever starts first, so the <c>//</c> of an address in a string hides nothing after it.</summary>
    private static readonly Regex StringOrComment = new(
        """"
        (?<text>"""[\s\S]*?"""|(?:\$+@|@\$*)"(?:[^"]|"")*"|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])+')|//[^\n]*|/\*[\s\S]*?\*/
        """");

    private static string WithoutComments(string code) =>
        StringOrComment.Replace(code, m => m.Groups["text"].Success ? m.Value : " ");

    private static List<string> Check(IEnumerable<(string Path, string Text)> files)
    {
        var failures = new List<string>();
        var used = new HashSet<(string What, string Path)>();
        foreach (var (path, text) in files)
        {
            var code = WithoutComments(text);
            foreach (var reach in Reaches)
            {
                if (!Regex.IsMatch(code, reach.Pattern))
                    continue;
                if (reach.Allowed.Contains(path))
                    used.Add((reach.What, path));
                else
                    failures.Add($"{path} {reach.What}");
            }
            foreach (var (what, use, setting) in Guarded)
                if (Regex.Count(code, use) > Regex.Count(code, setting))
                    failures.Add($"{path} {what}");
        }
        failures.AddRange(Reaches.SelectMany(r => r.Allowed.Where(p => !used.Contains((r.What, p)))
            .Select(p => $"{p} is listed but no longer {r.What}; take it off the list")));
        return failures;
    }

    private static List<(string Path, string Text)> ShippingSources() =>
        ShippingProjects.SelectMany(p => RepoText.Files(p, "*.cs")).ToList();

    [Fact]
    public void OnlyTheListedFilesReachOutsideTheDocument() => Check(ShippingSources()).Should().BeEmpty();

    [Fact]
    public void EveryProjectIsListedAsShippingOrNot() =>
        Directory.EnumerateDirectories(RepoText.Root, "Excise.*")
            .Where(d => Directory.EnumerateFiles(d, "*.csproj").Any())
            .Select(d => Path.GetFileName(d)!)
            .Where(name => !name.EndsWith(".Tests", StringComparison.Ordinal))
            .Should().BeEquivalentTo(ShippingProjects.Concat(OtherProjects));

    [Fact]
    public void AComment_IsNotCode()
    {
        var files = ShippingSources();
        files.Add(("Excise.Core/Document/NewFile.cs", "var x = \"a\"; // new HttpClient()\n/* new HttpClient() */ var y = 1;"));
        Check(files).Should().BeEmpty();
    }

    [Theory]
    [InlineData("Process.Start(\"example\");", "starts a program")]
    [InlineData("await top.Launcher.LaunchUriAsync(uri);", "opens a link or file with the system")]
    [InlineData("await UrlOpener.OpenAsync(uri);", "asks for a link to be opened")]
    [InlineData("using var client = new HttpClient();", "uses the network")]
    [InlineData("var page = \"https://example.invalid\"; using var client = new HttpClient();", "uses the network")]
    [InlineData("var engine = new Jint.Engine();", "runs a script or loads code")]
    [InlineData("using var chain = new X509Chain();", "checks a certificate without turning off downloads")]
    [InlineData("using var reader = XmlReader.Create(stream);", "reads XML without limiting its DTD")]
    [InlineData("var xml = new XmlDocument();", "reads XML with a reader that has no DTD setting")]
    public void ANewWayOut_IsCaught(string code, string what)
    {
        var files = ShippingSources();
        files.Add(("Excise.Core/Document/NewFile.cs", code));
        Check(files).Should().Equal($"Excise.Core/Document/NewFile.cs {what}");
    }
}
