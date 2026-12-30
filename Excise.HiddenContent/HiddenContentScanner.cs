using System.Globalization;
using Excise.Attachments;
using Excise.Content;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Localization;
using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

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
    /// <param name="drawPage">
    /// Draws scanned pages, to find searchable text where the scan shows nothing. Without it such text is not told apart.
    /// </param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static HiddenContentReport Scan(
        PdfDocument document, IProgress<HiddenContentProgress>? progress = null, CancellationToken cancellationToken = default,
        DrawPage? drawPage = null)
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
                pages.Add(page, PageContentWalk.Run(page, annotations, layers, fonts, cancellationToken, drawPage: drawPage));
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
                layer.Prints ? Messages.ThisLayerIsOffOnScreen : Messages.ThisLayerIsOff)
            {
                Name = layer.Name,
                IsForPaper = layer.Prints,
                Places = layer.Places.ToList(),
            });
        var isFileChecked = true;
        AddInFile(Attachments);
        AddInFile(Scripts);
        AddInFile(Details);
        if (document.Catalog.ResolveStream(document, "Metadata") is { } details && CarrierTextRecovery.CannotBeRead(details))
            isFileChecked = false;

        return new HiddenContentReport(
            [.. findings.OrderBy(f => f.Group).ThenBy(f => f.PageNumber ?? int.MaxValue)], pages.NotFullyChecked, isFileChecked,
            pages.UncheckedDrawing.Count == 0 ? null : pages.UncheckedDrawing);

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
        /// <summary>What a page has beyond this goes in one row.</summary>
        private const int MostPicturesPerPage = 50;

        private readonly PlaceList _marks = new();
        private readonly PlaceList _scans = new();
        private readonly PlaceList _extended = new();
        private readonly Dictionary<(HiddenContentKind, string), (HiddenContentFinding Finding, PlaceList Places)> _rows = [];

        public List<int> NotFullyChecked { get; } = [];
        public List<int> UncheckedDrawing { get; } = [];

        public void Add(PdfPage page, PageContentWalk walk)
        {
            var number = page.PageNumber;
            if (!walk.IsComplete)
                NotFullyChecked.Add(number);
            if (walk.HasUncheckedDrawing)
                UncheckedDrawing.Add(number);

            var block = 0;
            foreach (var hidden in walk.HiddenText)
            {
                // The same words hidden the same way on many pages are one row; twice on a page they are two.
                block++;
                AddRow(number, hidden.Area, new(hidden.Kind, hidden.Explanation) { Text = hidden.Text },
                    hidden.Text + "\0" + hidden.Explanation, block);
            }
            if (walk.ScanText is { } scan)
                _scans.Add(number, scan, walk.ScanWords);
            if (walk.ExtendedContent is { } extended)
                _extended.Add(number, extended);

            AddTransparent(number, walk.TransparentPictures);
            if (walk.TextOutside.Area is { } text)
                AddRow(number, text, new(HiddenContentKind.TextOutsidePage, Messages.OutsideTheVisiblePage) { Text = walk.OutsideText },
                    // The line a print file carries beside every page differs in its page number and time.
                    string.Concat(walk.OutsideText.Where(c => !char.IsDigit(c))), 0);
            if (walk.PicturesOutside is { Area: { } pictures, Count: var pictureCount })
                AddRow(number, pictures, new(HiddenContentKind.PictureOutsidePage,
                    MessageText.Plural(Messages.ResourceManager, nameof(Messages.PicturesOutsideThePage_Other), pictureCount)),
                    PlaceKey(pictures, pictureCount), 0);
            if (walk.DrawingsOutside is { Area: { } drawings, Count: var drawingCount })
            {
                if (OutsideContent.HasPrintersMargin(page))
                    _marks.Add(number, drawings);
                else
                    AddRow(number, drawings, new(HiddenContentKind.DrawingOutsidePage, Messages.LinesOrShapesOutsideTheVisible),
                        PlaceKey(drawings, drawingCount), 0);
            }
        }

        /// <summary>The same picture at the same place on many pages is one row.</summary>
        private void AddTransparent(int page, List<TransparentPicture> pictures)
        {
            for (var i = 0; i < Math.Min(pictures.Count, MostPicturesPerPage); i++)
                AddRow(page, pictures[i].Area, new(HiddenContentKind.TransparentPicture,
                    MessageText.Format(Messages.TransparentPictureOfPixels, pictures[i].Width, pictures[i].Height)),
                    string.Create(CultureInfo.InvariantCulture, $"{PlaceKey(pictures[i].Area, 1)} {pictures[i].Width} {pictures[i].Height}"), i + 1);
            if (pictures.Count > MostPicturesPerPage)
                AddRow(page, pictures.Skip(MostPicturesPerPage).Select(p => p.Area).Aggregate(PlaceList.Union),
                    new(HiddenContentKind.TransparentPicture, Messages.MoreTransparentPictures), "more", 0);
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

        public IEnumerable<HiddenContentFinding> ToFindings()
        {
            foreach (var (finding, places) in _rows.Values)
                yield return finding with { Places = places.ToList() };
            if (_scans.Count > 0)
                yield return new(HiddenContentKind.ScanTextLayer, Messages.TheSearchableTextOfScannedPages)
                { Places = _scans.ToList() };
            if (_marks.Count > 0)
                yield return new(HiddenContentKind.PrinterMarks, Messages.PrintersMarksOutsideTheVisiblePage)
                { Places = _marks.ToList() };
            if (_extended.Count > 0)
                yield return new(HiddenContentKind.ExtendedLayerContent,
                    Messages.NotShownHereButSomeOther)
                { Places = _extended.ToList() };
        }
    }

    // ── In the file, not on a page ────────────────────────────────────────

    private static IEnumerable<HiddenContentFinding> Attachments(PdfDocument document, CancellationToken cancellationToken)
    {
        foreach (var file in PdfAttachmentGraph.Enumerate(document))
            yield return new(HiddenContentKind.Attachment,
                file.PageNumber == null ? Messages.AFileAttachedToTheDocument : Messages.AFileAttachedToThisPage)
            {
                Name = file.Name,
                Places = file.PageNumber is { } page ? [new(page, null)] : [],
            };
    }

    /// <summary>The title of a cleaned PDF/UA document, which must have one.</summary>
    internal const string PlaceholderTitle = "Untitled";

    private static IEnumerable<HiddenContentFinding> Details(PdfDocument document, CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var detail in CarrierTextRecovery.ScanDocumentDetails(document, cancellationToken))
            // XMP repeats what the older details dictionary says. PDF/UA requires a title, so a cleaned copy has one.
            if (detail.Text != PlaceholderTitle && seen.Add(detail.Text))
                yield return new(HiddenContentKind.DocumentDetail, Messages.StoredInTheDocumentsDetails)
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
                yield return new(HiddenContentKind.Script, Messages.AScriptOfTheDocument)
                {
                    Name = string.IsNullOrEmpty(script.Location) ? null : script.Location,
                    Text = script.Text,
                };
            else
                others.Add(script);
        }

        if (others.Count > 0)
            yield return new(HiddenContentKind.Script, MessageText.Plural(Messages.ResourceManager, nameof(Messages.ScriptsOnFieldsLinksPages_Other), others.Count))
            {
                Text = Joined(others),
                Places = [.. others.Where(s => s.PageNumber > 0).Select(s => s.PageNumber).Distinct().Order()
                    .Select(p => new HiddenContentPlace(p, null))],
            };
        if (xfa.Count > 0)
            yield return new(HiddenContentKind.Script, MessageText.Plural(Messages.ResourceManager, nameof(Messages.ScriptsInXfaForm_Other), xfa.Count)) { Text = Joined(xfa), IsInXfa = true };

        static string Joined(List<CarrierTextRecovery.CarrierText> scripts)
        {
            var text = string.Join("\n\n", scripts.Take(20).Select(s => s.Text));
            return text.Length > TextJoiner.MaxLength ? text[..TextJoiner.MaxLength] + "…"
                : scripts.Count > 20 ? text + "\n\n…" : text;
        }
    }
}
