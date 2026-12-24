using System.Globalization;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;

namespace Excise.Core.HiddenContent;

/// <summary>
/// The checks behind the Hidden Content panel (#2687, #2697): everything in a document that no page shows,
/// each with its place and a plain reason. It changes nothing and removes nothing.
/// </summary>
/// <remarks>
/// <para>Text inside pictures is never checked. Neither is text that tiling patterns, soft masks and Type 3
/// glyph procedures draw.</para>
/// <para>What repeats is one finding with several places: the searchable text of a scan, printer's marks, a
/// layer's content, and the same hidden text on many pages.</para>
/// </remarks>
internal static class HiddenContentScanner
{
    /// <summary>
    /// Checks the whole document as it is in memory, unsaved changes included. It takes about as long as reading
    /// all its text, so run it on a background thread. Nothing else may use <paramref name="document"/>
    /// meanwhile: give it a copy of the open one.
    /// </summary>
    /// <param name="progress">Told after every page.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static HiddenContentReport Scan(
        PdfDocument document, IProgress<HiddenContentProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var layers = new HiddenLayers(document);
        var fields = new HiddenFields(document, layers);
        var findings = new List<HiddenContentFinding>(fields.InForm(cancellationToken));
        var pages = new PageFindings();
        var fonts = new ContentStreamWalker.FontCache();

        for (var number = 1; number <= document.PageCount; number++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var page = document.GetPage(number);
                var annotations = page.GetAnnotations();
                findings.AddRange(fields.OnPage(page, annotations));
                pages.Add(page, PageContentWalk.Run(page, annotations, layers, fonts, cancellationToken));
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                pages.NotFullyChecked.Add(number);
            }
            progress?.Report(new HiddenContentProgress(number, document.PageCount));
        }

        findings.AddRange(pages.ToFindings());
        foreach (var layer in layers.Found.Where(l => l.Places.Count > 0))
            findings.Add(new(layer.Prints ? HiddenContentKind.LayerOnlyPrinted : HiddenContentKind.LayerNotShown,
                layer.Prints ? "This layer is off on screen and prints." : "This layer is off.")
            {
                Name = layer.Name,
                Places = layer.Places.ToList(),
            });
        var isFileChecked = true;
        AddInFile(Attachments);
        AddInFile(Scripts);
        AddInFile(Details);

        return new HiddenContentReport(
            [.. findings.OrderBy(f => f.Group).ThenBy(f => f.PageNumber ?? int.MaxValue)], pages.NotFullyChecked, isFileChecked);

        // A damaged file can have pages or names that lead nowhere.
        void AddInFile(Func<PdfDocument, CancellationToken, IEnumerable<HiddenContentFinding>> check)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                findings.AddRange(check(document, cancellationToken).ToList());
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                isFileChecked = false;
            }
        }
    }

    // ── Page content, over all pages ──────────────────────────────────────

    private sealed class PageFindings
    {
        private readonly PlaceList _marks = new();
        private readonly PlaceList _scans = new();
        private readonly PlaceList _extended = new();
        private readonly Dictionary<(HiddenContentKind, string), (HiddenContentFinding Finding, PlaceList Places)> _rows = [];

        public List<int> NotFullyChecked { get; } = [];

        public void Add(PdfPage page, PageContentWalk walk)
        {
            var number = page.PageNumber;
            if (!walk.IsComplete)
                NotFullyChecked.Add(number);

            var block = 0;
            foreach (var hidden in walk.HiddenText)
            {
                // The same words hidden the same way on many pages are one row; twice on a page they are two.
                block++;
                AddRow(number, hidden.Area, new(hidden.Kind, hidden.Explanation) { Text = hidden.Text },
                    hidden.Text + "\0" + hidden.Explanation, block);
            }
            if (walk.ScanText is { } scan)
                _scans.Add(number, scan);
            if (walk.ExtendedContent is { } extended)
                _extended.Add(number, extended);

            if (walk.TextOutside.Area is { } text)
                AddRow(number, text, new(HiddenContentKind.TextOutsidePage, "Outside the visible page.") { Text = walk.OutsideText },
                    // The line a print file carries beside every page differs in its page number and time.
                    string.Concat(walk.OutsideText.Where(c => !char.IsDigit(c))), 0);
            if (walk.PicturesOutside is { Area: { } pictures, Count: var pictureCount })
                AddRow(number, pictures, new(HiddenContentKind.PictureOutsidePage,
                    pictureCount == 1 ? "A picture outside the visible page." : $"{Number(pictureCount)} pictures outside the visible page."),
                    PlaceKey(pictures, pictureCount), 0);
            if (walk.DrawingsOutside is { Area: { } drawings, Count: var drawingCount })
            {
                if (HasPrintersMargin(page))
                    _marks.Add(number, drawings);
                else
                    AddRow(number, drawings, new(HiddenContentKind.DrawingOutsidePage, "Lines or shapes outside the visible page."),
                        PlaceKey(drawings, drawingCount), 0);
            }
        }

        private void AddRow(int page, PdfRectangle area, HiddenContentFinding finding, string key, int block)
        {
            if (_rows.TryGetValue((finding.Kind, key), out var row) && row.Places.LastPage == page)
                key += "\0" + block.ToString(CultureInfo.InvariantCulture);
            if (!_rows.TryGetValue((finding.Kind, key), out row))
                _rows[(finding.Kind, key)] = row = (finding, new PlaceList());
            row.Places.Add(page, area);
        }

        private static string PlaceKey(PdfRectangle area, int count) => string.Create(CultureInfo.InvariantCulture,
            $"{area.Left:F0} {area.Bottom:F0} {area.Right:F0} {area.Top:F0} {count}");

        private static string Number(int count) => count.ToString(CultureInfo.InvariantCulture);

        /// <summary>§14.11.2: a trim or bleed box inside the media box says that the rest is cut off after printing.</summary>
        private static bool HasPrintersMargin(PdfPage page)
        {
            var sheet = page.MediaBox.Normalize();
            return Inside("TrimBox", page.TrimBox) || Inside("BleedBox", page.BleedBox);

            bool Inside(string key, PdfRectangle box) => page.Dictionary.ContainsKey(key)
                && box.Width * box.Height > 0 && box.Width * box.Height < sheet.Width * sheet.Height * 0.995;
        }

        public IEnumerable<HiddenContentFinding> ToFindings()
        {
            foreach (var (finding, places) in _rows.Values)
                yield return finding with { Places = places.ToList() };
            if (_scans.Count > 0)
                yield return new(HiddenContentKind.ScanTextLayer, "The searchable text of scanned pages, behind or over their pictures.")
                { Places = _scans.ToList() };
            if (_marks.Count > 0)
                yield return new(HiddenContentKind.PrinterMarks, "Printer's marks outside the visible page.")
                { Places = _marks.ToList() };
            if (_extended.Count > 0)
                yield return new(HiddenContentKind.ExtendedLayerContent,
                    "Not shown here, but some other PDF viewers show it. Show Extended Layer Content reveals it.")
                { Places = _extended.ToList() };
        }
    }

    // ── In the file, not on a page ────────────────────────────────────────

    private static IEnumerable<HiddenContentFinding> Attachments(PdfDocument document, CancellationToken cancellationToken)
    {
        foreach (var file in PdfAttachmentGraph.Enumerate(document))
            yield return new(HiddenContentKind.Attachment,
                file.PageNumber == null ? "A file attached to the document." : "A file attached to this page.")
            {
                Name = file.Name,
                Places = file.PageNumber is { } page ? [new(page, null)] : [],
            };
    }

    private static IEnumerable<HiddenContentFinding> Details(PdfDocument document, CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var detail in CarrierTextRecovery.ScanDocumentDetails(document, cancellationToken))
            // XMP repeats what the older details dictionary says.
            if (seen.Add(detail.Text))
                yield return new(HiddenContentKind.DocumentDetail, "Stored in the document's details.")
                {
                    Name = detail.Carrier.Replace("/Info /", "", StringComparison.Ordinal).Replace("XMP ", "", StringComparison.Ordinal),
                    Text = detail.Text,
                };
    }

    /// <summary>One row for each script of the document itself; one for all those of fields, links and pages.</summary>
    private static IEnumerable<HiddenContentFinding> Scripts(PdfDocument document, CancellationToken cancellationToken)
    {
        var scripts = CarrierTextRecovery.ScanScripts(document, cancellationToken);
        var others = new List<CarrierTextRecovery.CarrierText>();
        var xfa = new List<CarrierTextRecovery.CarrierText>();
        foreach (var script in scripts)
        {
            if (!script.Carrier.StartsWith("JavaScript", StringComparison.Ordinal))
                xfa.Add(script);
            else if (script.Carrier.Contains("(document ", StringComparison.Ordinal)
                     || script.Carrier.Contains("(/OpenAction", StringComparison.Ordinal))
                yield return new(HiddenContentKind.Script, "A script of the document.")
                {
                    Name = string.IsNullOrEmpty(script.Location) ? null : script.Location,
                    Text = script.Text,
                };
            else
                others.Add(script);
        }

        if (others.Count > 0)
            yield return new(HiddenContentKind.Script, $"{Count(others.Count)} on form fields, links or pages.")
            {
                Text = Joined(others),
                Places = [.. others.Where(s => s.PageNumber > 0).Select(s => s.PageNumber).Distinct().Order()
                    .Select(p => new HiddenContentPlace(p, null))],
            };
        if (xfa.Count > 0)
            yield return new(HiddenContentKind.Script, $"{Count(xfa.Count)} in the XFA form.") { Text = Joined(xfa) };

        static string Count(int n) => n == 1 ? "1 script" : string.Create(CultureInfo.InvariantCulture, $"{n} scripts");

        static string Joined(List<CarrierTextRecovery.CarrierText> scripts)
        {
            var text = string.Join("\n\n", scripts.Take(20).Select(s => s.Text));
            return text.Length > TextJoiner.MaxLength ? text[..TextJoiner.MaxLength] + "…"
                : scripts.Count > 20 ? text + "\n\n…" : text;
        }
    }
}
