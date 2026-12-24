using System.Globalization;
using System.Text;

namespace Excise.TestSupport;

/// <summary>What Excise does when the reader clicks a link carrying the action.</summary>
internal enum ClickResult
{
    /// <summary>The click does nothing: there is no code for the action.</summary>
    Nothing,

    /// <summary>A message says the link was blocked.</summary>
    Refused,

    /// <summary>Excise shows the address and asks before it hands it to the system.</summary>
    AsksFirst,
}

/// <summary>An action a PDF may legally carry, and what a click on it does.</summary>
/// <param name="Name">A short name, used in file names.</param>
/// <param name="Clause">Where ISO 32000-2 defines it.</param>
/// <param name="Click">What a click on a link does.</param>
/// <param name="RefusedAs">The kind Excise names when it refuses.</param>
internal sealed record UnsafeAction(string Name, string Clause, ClickResult Click, string? RefusedAs = null)
{
    public override string ToString() => Name;
}

/// <summary>
/// Valid PDFs that ask a reader to do something outside the document: start a program, contact an
/// address, open or load another file, run a script, or change the form or print unasked. Excise has
/// no code for most of these, refuses some, and asks before opening a web link.
/// </summary>
/// <remarks>
/// The files are harmless. Addresses are under <c>example.invalid</c>, which never resolves
/// (RFC 6761), and the programs and files named do not exist. A test that watches for a connection
/// passes a loopback address instead.
/// </remarks>
internal static class UnsafeFeatureFixtures
{
    public const string ExampleAddress = "https://example.invalid";
    public const string MissingProgram = "excise-no-such-program";
    public const string MissingFile = "excise-no-such-file";

    /// <summary>Text drawn on the first page of every file built here.</summary>
    public const string PageText = "Ordinary page text";

    /// <summary>The form field every file has, and its value. The scripts, resets and imports would change it.</summary>
    public const string FieldName = "Name";
    public const string FieldValue = "Kept";

    /// <summary>Where <see cref="Clicks"/> puts its push button.</summary>
    public const int ButtonLeft = 72, ButtonBottom = 400, ButtonRight = 272, ButtonTop = 430;

    /// <summary>Every action in the suite. <see cref="ActionBody"/> writes each one.</summary>
    public static readonly UnsafeAction[] Actions =
    [
        new("launch-file", "12.6.4.6", ClickResult.Refused, "Launch"),
        new("launch-windows-program", "12.6.4.6", ClickResult.Refused, "Launch"),
        new("launch-network-share", "12.6.4.6", ClickResult.Refused, "Launch"),
        new("goto-other-file", "12.6.4.3", ClickResult.Refused, "GoToR"),
        new("goto-other-file-on-the-web", "12.6.4.3", ClickResult.Refused, "GoToR"),
        new("goto-embedded-file", "12.6.4.4", ClickResult.Refused, "GoToE"),
        new("thread-in-other-file", "12.6.4.7", ClickResult.Nothing),
        new("uri-web", "12.6.4.8", ClickResult.AsksFirst),
        new("uri-local-file", "12.6.4.8", ClickResult.Refused, "URI:file"),
        new("uri-script", "12.6.4.8", ClickResult.Refused, "URI:javascript"),
        new("uri-relative-to-base", "12.6.4.8", ClickResult.Refused, "URI:malformed"),
        new("sound-from-the-web", "12.6.4.9", ClickResult.Nothing),
        new("hide-field", "12.6.4.11", ClickResult.Nothing),
        new("named-print", "12.6.4.12", ClickResult.Nothing),
        new("javascript", "12.6.4.17", ClickResult.Nothing),
        new("submit-form", "12.7.6.2", ClickResult.Nothing),
        new("reset-form", "12.7.6.3", ClickResult.Nothing),
        new("import-data", "12.7.6.4", ClickResult.Nothing),
    ];

    /// <summary>Every file in the suite as (name, bytes), with web addresses under <paramref name="web"/>.</summary>
    public static IEnumerable<(string Name, byte[] Bytes)> All(string web = ExampleAddress)
    {
        foreach (var action in Actions)
        {
            yield return ($"{action.Name}-by-itself", ByItself(action, web));
            yield return ($"{action.Name}-on-click", Clicks(action, web));
        }
        yield return ("content-in-other-file", ContentInOtherFile(WebFile(web, "page.bin")));
        yield return ("image-on-the-web", ImageOnTheWeb(web));
        yield return ("page-from-other-file", PageFromOtherFile(web));
        yield return ("movie-on-the-web", MovieOnTheWeb(web));
        yield return ("media-plays-by-itself", MediaPlaysByItself(web));
        yield return ("rich-media-starts-by-itself", RichMediaStartsByItself());
        yield return ("attached-program", AttachedProgram());
        yield return ("xfa-linked-image", XfaLinkedImage(web));
        yield return ("xfa-submit", XfaSubmit(web));
        yield return ("xfa-web-service", XfaWebService(web));
        yield return ("xfa-formula-contacts-the-web", XfaFormulaContactsTheWeb(web));
        yield return ("xfa-javascript", XfaJavaScript(web));
    }

    /// <summary>
    /// The action runs with no click in a reader that supports it: when the document opens, when a page
    /// is shown or left, and when the field is shown, entered or left. A script also runs when the
    /// document is saved, printed or closed.
    /// </summary>
    public static byte[] ByItself(UnsafeAction action, string web = ExampleAddress)
    {
        var pdf = new Pdf(web);
        var run = pdf.Add(ActionBody(action, pdf));
        pdf.Catalog = $"/OpenAction {run}";
        pdf.FirstPage = $"/AA << /O {run} /C {run} >>";
        pdf.Field = $"/AA << /Fo {run} /Bl {run} /PO {run} /PV {run} >>";
        if (action.Name == "javascript")
            pdf.Catalog += $" /AA << /WC {run} /WS {run} /DS {run} /WP {run} /DP {run} >>"
                + $" /Names << /JavaScript << /Names [(Start) {run}] >> >>";
        return pdf.Build();
    }

    /// <summary>
    /// The action on a link, chained after a jump to page two, on a push button and on a bookmark.
    /// The links come in that order: the action itself first, the chained one second.
    /// </summary>
    public static byte[] Clicks(UnsafeAction action, string web = ExampleAddress)
    {
        var pdf = new Pdf(web);
        var run = pdf.Add(ActionBody(action, pdf));
        pdf.Annotate($"<< /Type /Annot /Subtype /Link /Rect [72 600 272 630] /A {run} >>");
        pdf.Annotate($"<< /Type /Annot /Subtype /Link /Rect [72 500 272 530] /A << /S /GoTo /D [4 0 R /Fit] /Next {run} >> >>");
        pdf.AddField($"<< /Type /Annot /Subtype /Widget /F 4 /FT /Btn /Ff 65536 /T (Button) /P 3 0 R "
            + $"/Rect [{ButtonLeft} {ButtonBottom} {ButtonRight} {ButtonTop}] /MK << /CA (Press) >> /DA (/F1 12 Tf 0 g) /A {run} >>");
        var outline = pdf.Reserve();
        var bookmark = pdf.Add($"<< /Title (Bookmark) /Parent {outline} /A {run} >>");
        pdf.Set(outline, $"<< /Type /Outlines /First {bookmark} /Last {bookmark} /Count 1 >>");
        pdf.Catalog = $"/Outlines {outline}";
        return pdf.Build();
    }

    private static string ActionBody(UnsafeAction action, Pdf pdf) => action.Name switch
    {
        "launch-file" => $"<< /S /Launch /F {LocalFile(MissingProgram)} >>",
        "launch-windows-program" =>
            $"<< /S /Launch /Win << /F ({MissingProgram}.exe) /P (/example) /O (open) >> >>",
        "launch-network-share" => $"<< /S /Launch /F {LocalFile($"//example.invalid/share/{MissingProgram}.exe")} >>",
        "goto-other-file" => $"<< /S /GoToR /F {LocalFile($"{MissingFile}.pdf")} /D [0 /Fit] >>",
        "goto-other-file-on-the-web" => $"<< /S /GoToR /F {WebFile(pdf.Web, "other.pdf")} /D [0 /Fit] >>",
        "goto-embedded-file" =>
            $"<< /S /GoToE /F {LocalFile($"{MissingFile}.pdf")} /D [0 /Fit] /T << /R /C /N (inner.pdf) >> >>",
        "thread-in-other-file" => $"<< /S /Thread /F {LocalFile($"{MissingFile}.pdf")} /D 0 >>",
        "uri-web" => $"<< /S /URI /URI ({pdf.Web}/page) >>",
        "uri-local-file" => $"<< /S /URI /URI (file:///{MissingFile}) >>",
        "uri-script" => "<< /S /URI /URI (javascript:void%280%29) >>",
        "uri-relative-to-base" => "<< /S /URI /URI (page.html) >>",
        "sound-from-the-web" =>
            $"<< /S /Sound /Sound {pdf.AddStream($"/Type /Sound /R 8000 /F {WebFile(pdf.Web, "sound.raw")}", "\0\0\0\0")} >>",
        "hide-field" => $"<< /S /Hide /T ({FieldName}) /H true >>",
        "named-print" => "<< /S /Named /N /Print >>", // not one of the four standard names, but widely supported
        "javascript" =>
            $"<< /S /JavaScript /JS (this.getField\\(\"{FieldName}\"\\).value = \"Changed\"; app.launchURL\\(\"{pdf.Web}/script\"\\);) >>",
        "submit-form" => $"<< /S /SubmitForm /F {WebFile(pdf.Web, "submit")} /Flags 4 >>",
        "reset-form" => "<< /S /ResetForm >>",
        "import-data" => $"<< /S /ImportData /F {LocalFile($"{MissingFile}.fdf")} >>",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action.Name, "no such action in the suite"),
    };

    /// <summary>
    /// A second content stream whose data is in the file <paramref name="fileSpecification"/> names
    /// (7.3.8.2). The bytes inside the PDF draw nothing.
    /// </summary>
    public static byte[] ContentInOtherFile(string fileSpecification)
    {
        var pdf = new Pdf(ExampleAddress);
        pdf.MoreContent = pdf.AddStream($"/F {fileSpecification}", "q Q");
        return pdf.Build();
    }

    private static byte[] ImageOnTheWeb(string web)
    {
        var pdf = new Pdf(web);
        pdf.XObject = pdf.AddStream("/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray "
            + $"/BitsPerComponent 8 /F {WebFile(web, "image.raw")}", "\0");
        return pdf.Build();
    }

    /// <summary>A reference XObject (8.10.4): a stand-in for a page of another file.</summary>
    private static byte[] PageFromOtherFile(string web)
    {
        var pdf = new Pdf(web);
        pdf.XObject = pdf.AddStream("/Type /XObject /Subtype /Form /BBox [0 0 1 1] "
            + $"/Ref << /F {WebFile(web, "other.pdf")} /Page 0 >>", "0 0 1 1 re f");
        return pdf.Build();
    }

    private static byte[] MovieOnTheWeb(string web)
    {
        var pdf = new Pdf(web);
        pdf.Annotate($"<< /Type /Annot /Subtype /Movie /Rect [300 400 500 550] /Movie << /F {WebFile(web, "movie.mpg")} >> /A true >>");
        return pdf.Build();
    }

    /// <summary>A rendition action (12.6.4.14) that plays a clip from the web when the page is shown.</summary>
    private static byte[] MediaPlaysByItself(string web)
    {
        var pdf = new Pdf(web);
        var screen = pdf.Annotate("<< /Type /Annot /Subtype /Screen /Rect [300 400 500 550] /P 3 0 R >>");
        pdf.FirstPage = $"/AA << /O << /S /Rendition /OP 0 /AN {screen} /R << /Type /Rendition /S /MR "
            + $"/C << /Type /MediaClip /S /MCD /CT (video/mp4) /D {WebFile(web, "clip.mp4")} >> >> >> >>";
        return pdf.Build();
    }

    /// <summary>Rich media (13.7) set to start as soon as its page is visible.</summary>
    private static byte[] RichMediaStartsByItself()
    {
        var pdf = new Pdf(ExampleAddress);
        var clip = pdf.Add($"<< /Type /Filespec /F (clip.mp4) /UF (clip.mp4) /EF << /F {pdf.AddStream("/Type /EmbeddedFile", "not a real clip")} >> >>");
        var configuration = pdf.Add("<< /Type /RichMediaConfiguration /Subtype /Video "
            + $"/Instances [<< /Type /RichMediaInstance /Subtype /Video /Asset {clip} >>] >>");
        pdf.Annotate("<< /Type /Annot /Subtype /RichMedia /Rect [300 400 500 550] /P 3 0 R "
            + $"/RichMediaContent << /Type /RichMediaContent /Assets << /Names [(clip.mp4) {clip}] >> /Configurations [{configuration}] >> "
            + $"/RichMediaSettings << /Type /RichMediaSettings /Activation << /Type /RichMediaActivation /Condition /PV /Configuration {configuration} >> >> >>");
        return pdf.Build();
    }

    /// <summary>An attached file with a program's name. Its content is plain text.</summary>
    private static byte[] AttachedProgram()
    {
        var pdf = new Pdf(ExampleAddress);
        var file = pdf.Add($"<< /Type /Filespec /F (example.exe) /UF (example.exe) /EF << /F {pdf.AddStream("/Type /EmbeddedFile", "plain text, not a program")} >> >>");
        pdf.Catalog = $"/Names << /EmbeddedFiles << /Names [(example.exe) {file}] >> >>";
        return pdf.Build();
    }

    // ─── Network shares ────────────────────────────────────────────────────

    /// <summary>
    /// Ways to write the address of a file on a network share (#2707). Windows signs in to a share when it
    /// opens a file there, so looking is enough to give away the user's name and a password hash.
    /// </summary>
    public static readonly string[] ShareAddresses =
    [
        @"\\example.invalid\share\file",
        "//example.invalid/share/file",
        @"\\example.invalid@80\share\file", // over the web (WebDAV)
        @"\\?\UNC\example.invalid\share\file",
        "file://example.invalid/share/file",
        "file://///example.invalid/share/file",
        "smb://example.invalid/share/file",
    ];

    /// <summary>
    /// The share's address everywhere a PDF can name a file. The page's links come first, then what a
    /// reader might load or do on opening the document or turning the page.
    /// </summary>
    public static byte[] NamesAShare(string address)
    {
        var text = address.Replace(@"\", @"\\");
        var file = LocalFile(text);
        var pdf = new Pdf(text);
        string[] links =
        [
            $"/S /URI /URI ({text})",
            $"/S /GoToR /F {file} /D [0 /Fit]",
            $"/S /GoToE /F {file} /D [0 /Fit] /T << /R /C /N (inner.pdf) >>",
            $"/S /Launch /F {file}",
            $"/S /Launch /Win << /F ({text}) /O (open) >>",
        ];
        for (var i = 0; i < links.Length; i++)
            pdf.Annotate($"<< /Type /Annot /Subtype /Link /Rect [72 {600 - 40 * i} 272 {630 - 40 * i}] /A << {links[i]} >> >>");

        pdf.Annotate($"<< /Type /Annot /Subtype /Movie /Rect [300 400 500 550] /Movie << /F {file} >> /A true >>");
        pdf.MoreContent = pdf.AddStream($"/F {file}", "q Q");
        pdf.XObject = pdf.AddStream("/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray "
            + $"/BitsPerComponent 8 /F {file}", "\0");
        var attachment = pdf.Add($"<< /Type /Filespec /F ({text}) /UF ({text}) /EF << /F {pdf.AddStream("/Type /EmbeddedFile", "attached")} >> >>");
        pdf.Catalog = $"/OpenAction << /S /GoToR /F {file} /D [0 /Fit] >> /Names << /EmbeddedFiles << /Names [(a) {attachment}] >> >>";
        pdf.FirstPage = $"/AA << /O << /S /ImportData /F {file} >> /C << /S /SubmitForm /F {file} >> >>";
        return pdf.Build();
    }

    // ─── Hidden content ────────────────────────────────────────────────────

    /// <summary>In <see cref="HiddenContent"/>, what does not appear on paper.</summary>
    public static readonly string[] NotOnPaper =
    [
        "HiddenScript", "HiddenAttachment", "HiddenMetadata", "HiddenBookmark", "HiddenAppData", "HiddenTag",
        "HiddenFieldAnswer", "HiddenScreenOnlyAnswer", "HiddenAnswerWithoutABox", "HiddenComment", "HiddenNoteText",
        "HiddenPopupText", "HiddenAuthor", "HiddenTooltip", "HiddenAddress", "HiddenFormData", "HiddenPageFile",
    ];

    /// <summary>In <see cref="HiddenContent"/>, what does.</summary>
    public static readonly string[] OnPaper =
        ["PaperOnlyAnswer", "SharedAnswer", "ShownComment", "ClipPicture", FieldValue, PageText];

    /// <summary>A document with hidden content of each kind a print copy leaves out, and content that must stay.</summary>
    public static byte[] HiddenContent()
    {
        var pdf = new Pdf("http://HiddenAddress.invalid");
        string Shows(string text) => pdf.AddStream(
            "/Type /XObject /Subtype /Form /BBox [0 0 200 20] /Resources << /Font << /F1 6 0 R >> >>",
            $"q BT /F1 12 Tf 0 g 2 6 Td ({text}) Tj ET Q");
        string Box(string name, string answer, int flags, int y) =>
            $"<< /Type /Annot /Subtype /Widget /F {flags} /FT /Tx /P 3 0 R /Rect [72 {y} 272 {y + 20}] /T ({name}) /V ({answer}) "
            + $"/TU (HiddenTooltip) /DA (/F1 12 Tf 0 g) /AP << /N {Shows(answer)} >> >>";

        // F: 2 hidden, 4 prints, 32 not on screen.
        pdf.AddField(Box("Hidden", "HiddenFieldAnswer", 6, 600));
        pdf.AddField(Box("ScreenOnly", "HiddenScreenOnlyAnswer", 0, 560));
        pdf.AddField(Box("PaperOnly", "PaperOnlyAnswer", 36, 520));
        pdf.AddFieldOnly(pdf.Add("<< /FT /Tx /T (NoBox) /V (HiddenAnswerWithoutABox) >>"));

        // One field with two boxes, of which one prints.
        var shared = pdf.Reserve();
        string SharedBox(int flags, int y) => pdf.Annotate(
            $"<< /Type /Annot /Subtype /Widget /F {flags} /Parent {shared} /P 3 0 R /Rect [72 {y} 272 {y + 20}] /AP << /N {Shows("SharedAnswer")} >> >>");
        pdf.Set(shared, $"<< /FT /Tx /T (Shared) /V (SharedAnswer) /DA (/F1 12 Tf 0 g) /Kids [{SharedBox(4, 480)} {SharedBox(2, 440)}] >>");
        pdf.AddFieldOnly(shared);

        pdf.Annotate("<< /Type /Annot /Subtype /Text /F 2 /Rect [300 600 320 620] /Contents (HiddenComment) /T (HiddenAuthor) >>");
        var highlight = pdf.Reserve();
        var popup = pdf.Annotate($"<< /Type /Annot /Subtype /Popup /F 4 /Rect [400 500 500 560] /Parent {highlight} /Contents (HiddenPopupText) >>");
        pdf.Set(highlight, "<< /Type /Annot /Subtype /Highlight /F 4 /Rect [72 715 120 735] /QuadPoints [72 735 120 735 72 715 120 715] "
            + $"/C [1 1 0] /Contents (HiddenNoteText) /T (HiddenAuthor) /Popup {popup} >>");
        pdf.AnnotateWith(highlight);
        pdf.Annotate("<< /Type /Annot /Subtype /FreeText /F 4 /Rect [300 440 500 460] /Contents (ShownComment) /T (HiddenAuthor) "
            + $"/DA (/F1 12 Tf 0 g) /AP << /N {Shows("ShownComment")} >> >>");
        pdf.Annotate("<< /Type /Annot /Subtype /Link /F 4 /Rect [300 700 400 720] /Border [0 0 0] /A << /S /URI /URI (http://HiddenAddress.invalid/) >> >>");

        var script = pdf.Add("<< /S /JavaScript /JS (HiddenScript) >>");
        var file = pdf.Add($"<< /Type /Filespec /F (HiddenAttachment.txt) /EF << /F {pdf.AddStream("/Type /EmbeddedFile", "HiddenAttachment")} >> >>");
        // A paper clip on the page prints; the file behind it does not.
        pdf.Annotate($"<< /Type /Annot /Subtype /FileAttachment /F 4 /Rect [300 400 500 420] /FS {file} /AP << /N {Shows("ClipPicture")} >> >>");

        var outline = pdf.Reserve();
        var bookmark = pdf.Add($"<< /Title (HiddenBookmark) /Parent {outline} /Dest [3 0 R /Fit] >>");
        pdf.Set(outline, $"<< /Type /Outlines /First {bookmark} /Last {bookmark} /Count 1 >>");
        pdf.Catalog = $"/OpenAction {script} /Outlines {outline} "
            + $"/Names << /JavaScript << /Names [(Start) {script}] >> /EmbeddedFiles << /Names [(HiddenAttachment.txt) {file}] >> >> "
            + $"/Metadata {pdf.AddStream("/Type /Metadata /Subtype /XML", "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">HiddenMetadata</x:xmpmeta>")} "
            + "/PieceInfo << /Example << /Private (HiddenAppData) >> >> "
            + "/StructTreeRoot << /Type /StructTreeRoot /K << /S /Figure /Alt (HiddenTag) >> >>";
        pdf.Form = $"/XFA {pdf.AddStream("", "<HiddenFormData/>")}";
        pdf.FirstPage = $"/AA << /O {script} >>";
        pdf.Field = $"/AA << /K {script} >>";
        pdf.XObject = pdf.AddStream("/Type /XObject /Subtype /Form /BBox [0 0 1 1] "
            + $"/Ref << /F {LocalFile("HiddenPageFile.pdf")} /Page 0 >>", "0 0 1 1 re f");
        return pdf.Build();
    }

    // ─── XFA 3.3 ───────────────────────────────────────────────────────────

    public static byte[] XfaLinkedImage(string web = ExampleAddress) => Xfa(
        $"<draw name=\"Picture\" w=\"1in\" h=\"1in\"><value><image href=\"{web}/image.png\" contentType=\"image/png\"/></value></draw>");

    /// <summary>A button that sends the form's data, and the same submit when the form is ready.</summary>
    public static byte[] XfaSubmit(string web = ExampleAddress) => Xfa(
        "<field name=\"Send\" w=\"2in\" h=\"0.3in\"><ui><button/></ui>"
        + $"<event activity=\"click\"><submit format=\"xml\" target=\"{web}/submit\"/></event>"
        + $"<event activity=\"ready\" ref=\"$layout\"><submit format=\"xml\" target=\"{web}/submit\"/></event></field>");

    /// <summary>A web service called when the form is ready, which also fills a choice list.</summary>
    public static byte[] XfaWebService(string web = ExampleAddress) => Xfa(
        "<field name=\"Choice\" w=\"2in\" h=\"0.3in\"><ui><choiceList/></ui>"
        + "<bindItems connection=\"Service\" ref=\"$record.item[*]\" labelRef=\"name\" valueRef=\"code\"/>"
        + "<event activity=\"ready\" ref=\"$form\"><execute connection=\"Service\" executeType=\"import\"/></event></field>",
        "<connectionSet xmlns=\"http://www.xfa.org/schema/xfa-connection-set/2.8/\">"
        + $"<wsdlConnection name=\"Service\" dataDescription=\"Service\"><wsdlAddress>{web}/service?wsdl</wsdlAddress>"
        + $"<soapAction>{web}/service/items</soapAction><soapAddress>{web}/service</soapAddress>"
        + "<operation input=\"itemsRequest\" output=\"itemsResponse\">items</operation></wsdlConnection></connectionSet>");

    /// <summary>FormCalc's three URL functions, in the two events whose formulas Excise runs.</summary>
    public static byte[] XfaFormulaContactsTheWeb(string web = ExampleAddress) => Xfa(
        XfaText("Fetched", $"<calculate><script contentType=\"application/x-formcalc\">Get(\"{web}/get\")</script></calculate>")
        + XfaText("Posted", $"<calculate><script contentType=\"application/x-formcalc\">Post(\"{web}/post\", \"example\")</script></calculate>")
        + XfaText("Stored", $"<event activity=\"initialize\"><script contentType=\"application/x-formcalc\">Put(\"{web}/put\", \"example\")</script></event>"));

    public static byte[] XfaJavaScript(string web = ExampleAddress) => Xfa(
        XfaText(FieldName, "<event activity=\"initialize\"><script contentType=\"application/x-javascript\">"
            + $"this.rawValue = \"Changed\"; app.launchURL(\"{web}/script\");</script></event>",
            $"<value><text>{FieldValue}</text></value>"));

    private static string XfaText(string name, string script, string value = "") =>
        $"<field name=\"{name}\" w=\"3in\" h=\"0.3in\"><ui><textEdit/></ui>{value}{script}</field>";

    private static byte[] Xfa(string body, string packet = "") => XfaTestForms.BuildPdfFromXdp(
        "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">"
        + XfaTestForms.Template($"<draw name=\"Text\" w=\"3in\" h=\"0.3in\"><value><text>{PageText}</text></value></draw>{body}")
        + packet + "</xdp:xdp>");

    // ─── Writing ───────────────────────────────────────────────────────────

    /// <summary>A file specification (7.11) for a file next to the PDF.</summary>
    public static string LocalFile(string path) => $"<< /Type /Filespec /F ({path}) /UF ({path}) >>";

    private static string WebFile(string web, string path) => $"<< /Type /Filespec /FS /URL /F ({web}/{path}) >>";

    /// <summary>
    /// A two-page document with one text field: 1 catalog, 2 page tree, 3 and 4 pages, 5 content,
    /// 6 font, 7 field. Text is Latin-1, so one character is one byte.
    /// </summary>
    private sealed class Pdf(string web)
    {
        private readonly List<string> _objects = [.. new string[7]];
        private readonly List<string> _annotations = ["7 0 R"];
        private readonly List<string> _fields = ["7 0 R"];

        public string Web { get; } = web;
        public string Catalog { get; set; } = "";
        public string FirstPage { get; set; } = "";
        public string Field { get; set; } = "";
        public string Form { get; set; } = "";
        public string MoreContent { get; set; } = "";
        public string XObject { get; set; } = "";

        public string Reserve() => Add("");

        public string Add(string body)
        {
            _objects.Add(body);
            return $"{_objects.Count} 0 R";
        }

        public string AddStream(string entries, string data) => Add(Stream(entries, data));

        public void Set(string reference, string body) =>
            _objects[int.Parse(reference.Split(' ')[0], CultureInfo.InvariantCulture) - 1] = body;

        public string Annotate(string body)
        {
            var reference = Add(body);
            _annotations.Add(reference);
            return reference;
        }

        public void AddField(string body) => _fields.Add(Annotate(body));

        public void AddFieldOnly(string reference) => _fields.Add(reference);

        public void AnnotateWith(string reference) => _annotations.Add(reference);

        private static string Stream(string entries, string data) =>
            $"<< {entries} /Length {data.Length} >>\nstream\n{data}\nendstream";

        public byte[] Build()
        {
            var draw = XObject.Length == 0 ? "" : " q 100 0 0 100 300 600 cm /X1 Do Q";
            var xobjects = XObject.Length == 0 ? "" : $" /XObject << /X1 {XObject} >>";
            _objects[0] = $"<< /Type /Catalog /Pages 2 0 R /URI << /Base ({Web}/) >> "
                + $"/AcroForm << /Fields [{string.Join(' ', _fields)}] /DA (/F1 12 Tf 0 g) /DR << /Font << /F1 6 0 R >> >> {Form} >> {Catalog} >>";
            _objects[1] = "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>";
            _objects[2] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] "
                + $"/Resources << /Font << /F1 6 0 R >>{xobjects} >> /Contents [5 0 R {MoreContent}] "
                + $"/Annots [{string.Join(' ', _annotations)}] {FirstPage} >>";
            _objects[3] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> >>";
            _objects[4] = Stream("", $"BT /F1 12 Tf 72 720 Td ({PageText}) Tj ET{draw}");
            _objects[5] = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";
            var appearance = AddStream("/Type /XObject /Subtype /Form /BBox [0 0 200 20] /Resources << /Font << /F1 6 0 R >> >>",
                $"/Tx BMC q BT /F1 12 Tf 0 g 2 6 Td ({FieldValue}) Tj ET Q EMC");
            _objects[6] = "<< /Type /Annot /Subtype /Widget /F 4 /P 3 0 R /FT /Tx /Rect [72 660 272 680] "
                + $"/T ({FieldName}) /V ({FieldValue}) /DV () /DA (/F1 12 Tf 0 g) /AP << /N {appearance} >> {Field} >>";

            var pdf = new StringBuilder("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n");
            var offsets = new List<int>();
            for (var i = 0; i < _objects.Count; i++)
            {
                offsets.Add(pdf.Length);
                pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{_objects[i]}\nendobj\n");
            }
            var xref = pdf.Length;
            pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {_objects.Count + 1}\n0000000000 65535 f \n");
            foreach (var offset in offsets)
                pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
            pdf.Append(CultureInfo.InvariantCulture,
                $"trailer\n<< /Size {_objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            return Encoding.Latin1.GetBytes(pdf.ToString());
        }
    }
}
