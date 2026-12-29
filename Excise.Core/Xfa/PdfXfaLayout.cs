using System.Xml.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Signatures;

namespace Excise.Core.Xfa;

/// <summary>The outcome of <see cref="PdfXfaLayout.ApplyXfaLayout"/>.</summary>
public enum XfaLayoutStatus
{
    /// <summary>
    /// The document is not a dynamic XFA form that asks to be rendered
    /// (catalog <c>/NeedsRendering true</c>); nothing was changed.
    /// </summary>
    NotDynamicXfa,

    /// <summary>The pages were already generated from the XFA form (by excise); nothing was changed.</summary>
    AlreadyLaidOut,

    /// <summary>The placeholder pages were replaced by the form's layout.</summary>
    LaidOut,

    /// <summary>The form could not be laid out; the document is unchanged.</summary>
    Failed,
}

/// <summary>Bounds for one layout run.</summary>
public sealed class XfaLayoutOptions
{
    /// <summary>Wall-clock limit for the whole run. The default is 15 seconds.</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Run the form's own scripts: <c>initialize</c>, <c>calculate</c> and <c>ready</c> before layout (#1570), so
    /// computed values and script-driven show or hide are laid out, and those of a field when it is filled.
    /// Default true. The name is from when only FormCalc ran; it covers JavaScript too (#2754).
    /// </summary>
    public bool RunFormCalc { get; init; } = true;

    /// <summary>Another limit for all scripts together than <see cref="XfaScripts.TotalTimeLimit"/>, for a test that a busy machine slows down.</summary>
    internal TimeSpan? ScriptTimeLimit { get; init; }

    /// <summary>
    /// Decodes the image formats Core does not (#1575): PNG, BMP and the like. Null (the
    /// default) draws JPEG only and reports the rest. Excise.App supplies one.
    /// </summary>
    public IXfaImageDecoder? ImageDecoder { get; init; }

    /// <summary>
    /// Generate the AcroForm fields ISO 32000-2 Annex K.2 asks for (#2028): field values move from the
    /// page content into read-only widgets. Default true. False reproduces the Phase 2 pages (values
    /// drawn on the page, no widgets), which the S1 oracles compare against.
    /// </summary>
    internal bool EmitWidgets { get; init; } = true;
}

/// <summary>What <see cref="PdfXfaLayout.ApplyXfaLayout"/> did, and what the rendition leaves out.</summary>
public sealed class XfaLayoutResult
{
    public XfaLayoutStatus Status { get; init; }

    /// <summary>The document's page count after the call.</summary>
    public int PageCount { get; init; }

    /// <summary>Why layout failed; null otherwise.</summary>
    public string? FailureReason { get; init; }

    /// <summary>The time limit stopped the layout: the form is too slow, not unsupported (#2630).</summary>
    internal bool TimedOut { get; init; }

    /// <summary>
    /// Parts of the form the rendition does not show or approximates (images,
    /// barcodes, unsupported references...), one line per kind.
    /// </summary>
    public IReadOnlyList<string> Omissions { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Scripts the form carries, which excise does not run (#1570, #1571),
    /// counted by the event that would run them (<c>initialize</c>,
    /// <c>calculate</c>, <c>click</c>...).
    /// </summary>
    public IReadOnlyDictionary<string, int> ScriptsNotRun { get; init; } = new Dictionary<string, int>();

    /// <inheritdoc cref="XfaReport.ScriptsAddSections"/>
    internal bool ScriptsAddSections { get; init; }

    /// <summary>Scripts that ran to the end, by the event that ran them.</summary>
    public IReadOnlyDictionary<string, int> ScriptsRun { get; init; } = new Dictionary<string, int>();

    /// <summary>Scripts that failed (their writes were undone), one line each.</summary>
    public IReadOnlyList<string> ScriptFailures { get; init; } = Array.Empty<string>();

    /// <summary>Messages the form's JavaScript shows as it opens (#2754). Document text: escape it for display.</summary>
    public IReadOnlyList<string> ScriptMessages { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Fields a script wrote a value onto. Those values are derived data: a term redaction cannot see
    /// them as the text that produced them (docs/architecture/xfa-rendering.md, decision 8).
    /// </summary>
    public IReadOnlyCollection<string> FieldsWrittenByScripts { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Every field and exclusion group of the merged form, with its page box, access, items and data
    /// binding (#2027). Filled when this call laid the form out (<see cref="XfaLayoutStatus.LaidOut"/>), and
    /// when it reopened a form excise laid out and could make it fillable again (#2031).
    /// </summary>
    internal IReadOnlyList<XfaFieldInfo> Fields { get; init; } = Array.Empty<XfaFieldInfo>();

    /// <summary>AcroForm fields generated for <see cref="Fields"/> (#2028); 0 when none were.</summary>
    internal int GeneratedFieldCount { get; init; }

    /// <summary>
    /// True when the form is certified (catalog <c>/Perms</c> names a DocMDP or UR3 signature) and
    /// every save of the laid-out document therefore removes that certification (#2024, decision 19
    /// of docs/architecture/xfa-rendering.md). What a save removed is in
    /// <see cref="PdfDocument.CertificationRemovals"/>.
    /// </summary>
    internal bool CertificationRemovedOnSave { get; init; }

    /// <summary>True when the document's pages now show the XFA form.</summary>
    public bool ShowsForm => Status is XfaLayoutStatus.LaidOut or XfaLayoutStatus.AlreadyLaidOut;
}

/// <summary>
/// Displays dynamic XFA forms (#1547 phase 2) by replacing their placeholder
/// pages with the form's initial layout. See
/// docs/architecture/xfa-rendering.md for the design and its limits.
/// </summary>
public static class PdfXfaLayout
{
    private const string PieceInfoOwner = "Excise";
    private const string MarkerKey = "XfaLayout";

    /// <summary>
    /// Lay out a dynamic XFA form into ordinary pages, in memory. The document
    /// is left untouched unless the whole layout succeeds. Only initialize, calculate and ready scripts run (see <see cref="XfaLayoutOptions.RunFormCalc"/>).
    /// </summary>
    /// <remarks>
    /// Costs one <see cref="PdfXfaDetection.DetectXfaForm"/> call on any other
    /// document. <c>/XFA</c> and <c>/NeedsRendering</c> are kept, so XFA
    /// viewers still regenerate the form from a saved copy; any redaction of
    /// the laid-out document removes them (see <see cref="RemoveXfaForm"/>).
    /// </remarks>
    public static XfaLayoutResult ApplyXfaLayout(
        this PdfDocument document,
        XfaLayoutOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= new XfaLayoutOptions();

        // Only a form that asks to be rendered (/NeedsRendering true, the
        // criterion pdf.js uses too) has placeholder pages. A document
        // classified dynamic only for lacking AcroForm widgets can carry real
        // page content (pdfium's rectangles_multi_page_xfa.pdf: five drawn
        // pages), which a layout must not replace.
        if (document.DetectXfaForm() != PdfXfaFormKind.Dynamic || !NeedsRendering(document))
            return new XfaLayoutResult { Status = XfaLayoutStatus.NotDynamicXfa, PageCount = document.PageCount };

        if (document.HasXfaLayoutPages())
        {
            // A copy an earlier excise saved is a laid-out form too: its saves strip what it still certifies.
            var certifiedCopy = StripCertificationOnSave(document);
            var reopened = Reopen(document, options, cancellationToken);
            return new XfaLayoutResult
            {
                Status = XfaLayoutStatus.AlreadyLaidOut,
                PageCount = document.PageCount,
                CertificationRemovedOnSave = certifiedCopy,
                Omissions = reopened.Report?.Notes ?? (IReadOnlyList<string>)Array.Empty<string>(),
                ScriptsNotRun = new Dictionary<string, int>(reopened.Report?.ScriptEvents ?? new Dictionary<string, int>()),
                ScriptsAddSections = reopened.Report?.ScriptsAddSections == true,
                ScriptsRun = new Dictionary<string, int>(reopened.Report?.ScriptsRun ?? new Dictionary<string, int>()),
                ScriptFailures = reopened.Report?.ScriptFailures ?? (IReadOnlyList<string>)Array.Empty<string>(),
                ScriptMessages = reopened.Report?.Messages ?? (IReadOnlyList<string>)Array.Empty<string>(),
                FieldsWrittenByScripts = reopened.Report?.ScriptWrites ?? (IReadOnlyCollection<string>)Array.Empty<string>(),
                Fields = document.XfaFillSession?.Fields ?? Array.Empty<XfaFieldInfo>(),
            };
        }

        var budget = new XfaBudget(options.TimeLimit, cancellationToken, new XfaScriptClock(cancellationToken, options.ScriptTimeLimit));
        if (!TryCompute(document, options, NothingShownOrHidden, new XfaLibraries(), budget, copy: null, lastResults: null, out var report, out var computed, out var reason))
            return Failed(document, reason, report, budget);

        // Only now touch the document, and undo everything on failure.
        int original = document.PageCount;
        var writer = new XfaPdfWriter(document, budget, report, options.ImageDecoder, options.EmitWidgets);
        try
        {
            var written = writer.Write(computed.Pages);
            MarkAll(written);
            for (int i = original - 1; i >= 0; i--)
                document.Pages.RemoveAt(i);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // Any failure while writing leaves the document as it was opened.
            writer.Abandon();
            while (document.PageCount > original)
                document.Pages.RemoveAt(document.PageCount - 1);
            if (ex is not XfaLayoutException)
                throw;
            return Failed(document, ex.Message, report, budget);
        }

        var (fields, generated) = FinishPages(document, computed, writer, options, NothingShownOrHidden, budget, report);
        var certified = StripCertificationOnSave(document);
        document.XfaFillSession = new XfaFillSession(options, computed.Form, fields)
        {
            CalculationProblems = report.CalculationProblems,
            Libraries = computed.Libraries,
        };

        return new XfaLayoutResult
        {
            Status = XfaLayoutStatus.LaidOut,
            CertificationRemovedOnSave = certified,
            PageCount = document.PageCount,
            Omissions = report.Notes,
            ScriptsNotRun = new Dictionary<string, int>(report.ScriptEvents),
            ScriptsAddSections = report.ScriptsAddSections,
            ScriptsRun = new Dictionary<string, int>(report.ScriptsRun),
            ScriptFailures = report.ScriptFailures,
            ScriptMessages = report.Messages,
            FieldsWrittenByScripts = report.ScriptWrites,
            Fields = fields,
            GeneratedFieldCount = generated,
        };
    }

    private const string LaidOutDifferently =
        "XFA: this version of excise lays the form out differently from the copy saved; the pages were laid out again";

    /// <summary>What reopening a laid-out form found: the in-memory layout's report, null when none ran.</summary>
    private sealed record ReopenOutcome(XfaReport? Report);

    /// <summary>
    /// #2031 (XFA Phase 3 S4): make a form excise laid out and saved fillable again. The form DOM and
    /// field map are rebuilt in memory (merge, scripts, layout; nothing is written) and kept as the
    /// document's <see cref="XfaFillSession"/>. Then decision 18 of docs/architecture/xfa-rendering.md:
    /// <list type="bullet">
    /// <item>the datasets still hash to what the pages record, and every generated field's <c>/V</c> is
    /// what the layout wrote: the pages are kept as they are;</item>
    /// <item>the datasets still match, but another application changed a field's <c>/V</c> since: that
    /// edit is newer, so it is written into the datasets, reported, and the form is laid out again;</item>
    /// <item>the datasets changed since (another application saved the form): the data wins, and the
    /// pages and fields are laid out again from it, which drops any stale <c>/V</c>.</item>
    /// </list>
    /// Pages an older version placed differently are laid out again too.
    /// A form whose pages were added, removed or reordered since, or that wrote its values on the page,
    /// keeps its pages and is not fillable; <see cref="PdfDocument.XfaFillRefusal"/> says why. A file
    /// another application rewrote without excise's marker is not a laid-out form and lays out afresh.
    /// </summary>
    private static ReopenOutcome Reopen(PdfDocument document, XfaLayoutOptions options, CancellationToken cancellationToken)
    {
        document.XfaFillSession = null;
        document.XfaFillRefusal = null;
        if (!options.EmitWidgets)
        {
            document.XfaFillRefusal = "it is shown without generated fields";
            return new ReopenOutcome(null);
        }

        var pages = document.Pages.ToList();
        string? recordedHash = null;
        bool hashesAgree = true, samePlaces = true;
        for (int i = 0; i < pages.Count; i++)
        {
            var record = IsMarked(document, pages[i]) ? XfaWidgetWriter.Record(document, pages[i]) : null;
            if (record == null
                || document.Resolve(record.GetOptional(XfaWidgetWriter.PageOrdinalKey) ?? PdfNull.Instance) is not PdfInteger { Value: var ordinal }
                || ordinal != i)
            {
                document.XfaFillRefusal = "pages were added, removed or reordered since excise laid it out";
                return new ReopenOutcome(null);
            }
            if (document.Resolve(record.GetOptional(XfaWidgetWriter.EngineKey) ?? PdfNull.Instance) is not PdfInteger { Value: var engine }
                || engine is < XfaWidgetWriter.OldestFillableEngineVersion or > XfaWidgetWriter.LayoutEngineVersion)
            {
                document.XfaFillRefusal = "an earlier version of excise laid it out; open the original form to fill it";
                return new ReopenOutcome(null);
            }
            samePlaces &= engine == XfaWidgetWriter.LayoutEngineVersion;
            var hash = (document.Resolve(record.GetOptional(XfaWidgetWriter.DatasetsHashKey) ?? PdfNull.Instance) as PdfString)?.Value;
            recordedHash ??= hash;
            hashesAgree &= hash != null && hash == recordedHash;
        }

        var budget = new XfaBudget(options.TimeLimit, cancellationToken, new XfaScriptClock(cancellationToken, options.ScriptTimeLimit));
        var presence = XfaWidgetWriter.ReadPresence(document, pages[0]);
        if (!TryCompute(document, options, presence, new XfaLibraries(), budget, copy: null, lastResults: null, out var report, out var computed, out var reason))
        {
            document.XfaFillRefusal = $"the form could not be laid out again: {reason}";
            return new ReopenOutcome(report);
        }

        var session = new XfaFillSession(options, computed.Form, Array.Empty<XfaFieldInfo>())
        {
            Scripts = budget.Scripts,
            Presence = presence,
            Libraries = computed.Libraries,
            CalculationProblems = report.CalculationProblems,
        };
        bool dataUnchanged = hashesAgree && computed.DatasetsHash == recordedHash;
        if (dataUnchanged && computed.Pages.Count == pages.Count)
        {
            try
            {
                session.Update(computed.Form, XfaFieldMap.Build(computed.Form, computed.Pages, pages, computed.XmlSignature, budget));
            }
            catch (XfaLayoutException ex)
            {
                document.XfaFillRefusal = $"its field map could not be built: {ex.Message}";
                return new ReopenOutcome(report);
            }
            document.XfaFillSession = session;
            if (!XfaDynamicFill.TakeWidgetEdits(document, session) && samePlaces)
                return new ReopenOutcome(report);
            if (!samePlaces)
                session.Note(LaidOutDifferently);
        }
        else
        {
            document.XfaFillSession = session;
            session.Note(dataUnchanged
                ? LaidOutDifferently
                : "XFA: the form data changed since excise laid this form out (another application saved it); the pages and " +
                  "fields were laid out again from the data");
        }

        try
        {
            foreach (var note in Relayout(document, session, cancellationToken))
                session.Note(note);
        }
        catch (InvalidOperationException ex)
        {
            // Relayout leaves the pages as they were. A value TakeWidgetEdits wrote stays in the datasets:
            // it is what the user's other application showed, and the next successful layout draws it.
            document.XfaFillSession = null;
            document.XfaFillRefusal = ex.Message;
        }
        return new ReopenOutcome(report);
    }

    /// <summary>The pure part of a layout: packets read, template merged with the data, scripts run, pages paginated.</summary>
    internal sealed record Computed(List<XfaPage> Pages, XfaFormNode Form, bool XmlSignature, string DatasetsHash, XfaLibraries Libraries);

    /// <summary>No event script has shown or hidden anything (<see cref="XfaFillSession.Presence"/>).</summary>
    private static readonly IReadOnlyDictionary<string, string> NothingShownOrHidden = new Dictionary<string, string>();

    /// <summary>
    /// #2690: the form as it is now, merged and calculated but not laid out, for the event scripts of a fill
    /// to work on. Throws <see cref="XfaLayoutException"/> when it cannot be read within <paramref name="budget"/>.
    /// <c>NewRow</c> makes one more instance of a subform of it, and <c>Data</c> is the record it was merged from.
    /// </summary>
    internal static (XfaFormNode Form, Func<System.Xml.Linq.XElement, XfaFormNode> NewRow, System.Xml.Linq.XElement? Data) MergeForEvents(PdfDocument document, XfaFillSession session, XfaBudget budget)
    {
        if (!XfaPackets.TryRead(document, out var packets, out var reason))
            throw new XfaLayoutException(reason);
        var (_, merge, form) = MergeAndCalculate(packets!, session.Options, session.Presence, session.Libraries, budget, new XfaReport(),
            new XfaPageCount(session.Copy?.PageCount ?? document.PageCount), lastResults: null);
        return (form, merge.NewInstance, packets!.DataRoot);
    }

    private static (XfaTemplate Template, XfaMerge Merge, XfaFormNode Form) MergeAndCalculate(
        XfaPackets packets, XfaLayoutOptions options, IReadOnlyDictionary<string, string> presence, XfaLibraries libraries, XfaBudget budget,
        XfaReport report, XfaPageCount pageCount, XfaFormNode? lastResults)
    {
        var template = packets.ResolveTemplate(budget, report);
        var merge = new XfaMerge(budget, report, packets.DataRoot, packets.Datasets);
        var form = merge.Merge(template.Root);
        if (options.RunFormCalc && lastResults != null)
            XfaScriptState.CarryOver(lastResults, form, presence, budget);
        else if (options.RunFormCalc)
            XfaScripts.Run(form, libraries, budget, report, presence, pageCount, packets.DataRoot);
        else
            XfaScriptState.Apply(form, presence, budget);
        return (template, merge, form);
    }

    /// <summary>Layouts before giving up on a form whose page count depends on the page count it shows (#2633).</summary>
    private const int MaxPageCountRounds = 3;

    /// <param name="copy">What a layout on a copy needs of the document it was taken from.</param>
    /// <param name="lastResults">The form before: what its scripts did is kept, and none runs.</param>
    private static bool TryCompute(
        PdfDocument document, XfaLayoutOptions options, IReadOnlyDictionary<string, string> presence, XfaLibraries libraries, XfaBudget budget,
        XfaFormCopy? copy, XfaFormNode? lastResults, out XfaReport report, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Computed? computed, out string reason)
    {
        computed = null;
        report = new XfaReport();
        try
        {
            if (!XfaPackets.TryRead(document, out var packets, out reason))
                return false;

            var datasetsHash = DatasetsHash(packets!.Datasets);
            // #2633: a calculation that asks for the page count gets the one the form had before. When the
            // form then takes another number of pages, it is calculated and laid out once more with that one.
            int count = copy?.PageCount ?? document.PageCount;
            var fonts = copy?.Fonts ?? XfaFormFonts.Read(document);
            for (int round = 1; ; round++)
            {
                report = new XfaReport();
                if (packets.DataUnreadable)
                    report.Note("the saved field values are not readable XML, so fields are shown without them");
                var pageCount = new XfaPageCount(count);
                var reported = report;
                var used = libraries.Copy();
                var (template, merge, form) = MergeAndCalculate(packets, options, presence, used, budget, report, pageCount, lastResults);
                var layout = new XfaLayout(budget, report, fonts);
                var pageAreas = ReadPageAreas(template.Root, merge, layout, budget, report,
                    options.RunFormCalc && lastResults == null
                        ? new Action<XfaFormNode, int>((area, page) => XfaScripts.RunPageArea(area, used, page, pageCount, budget, reported))
                        : null);
                var root = layout.Build(form, pageAreas[0].ContentAreas[0].W);
                var pages = new XfaPaginator(pageAreas, budget, report).Paginate(root);
                bool settled = !pageCount.Asked || pages.Count == count;
                if (!settled && round < MaxPageCountRounds)
                {
                    count = pages.Count;
                    continue;
                }
                if (!settled)
                    report.Note($"{XfaReport.LimitNote} the number of pages was still changing after {MaxPageCountRounds} layouts");
                computed = new Computed(pages, form, packets.HasXmlSignature, datasetsHash, used);
                return true;
            }
        }
        catch (XfaLayoutException ex)
        {
            reason = ex.Message;
            return false;
        }
    }

    private static void MarkAll(IEnumerable<PdfPage> written)
    {
        var stamp = new PdfString(PdfDate.Format(DateTimeOffset.UtcNow));
        foreach (var page in written)
            Mark(page, stamp);
    }

    /// <summary>
    /// With the written pages in their final place: the field map, the generated AcroForm fields, and
    /// the page content streams. Nothing here fails the layout: a map that runs out of budget leaves no
    /// field described (read as "nothing editable", never as a wrong field), and every value a widget
    /// does not take stays on its page, so a failure costs the widgets, never a value.
    /// </summary>
    private static (IReadOnlyList<XfaFieldInfo> Fields, int Generated) FinishPages(
        PdfDocument document, Computed computed, XfaPdfWriter writer, XfaLayoutOptions options,
        IReadOnlyDictionary<string, string> presence, XfaBudget budget, XfaReport report)
    {
        IReadOnlyList<XfaFieldInfo> fields;
        try
        {
            fields = XfaFieldMap.Build(computed.Form, computed.Pages, document.Pages.ToList(), computed.XmlSignature, budget);
        }
        catch (XfaLayoutException ex)
        {
            report.Note($"field map not built: {ex.Message}");
            fields = Array.Empty<XfaFieldInfo>();
        }

        // #2028: the fields K.2 asks for. Also with none: the pages' records (ordinal, engine, datasets
        // hash) are what lets a fill or an added instance (#2032) lay the form out again.
        var taken = new HashSet<(XfaFormNode, int)>();
        int generated = 0;
        if (options.EmitWidgets)
        {
            try
            {
                (taken, generated) = XfaWidgetWriter.Emit(document, fields, writer.FieldValues, computed.DatasetsHash, budget, report);
                XfaWidgetWriter.WritePresence(document, document.Pages[0], presence);
            }
            catch (XfaLayoutException ex)
            {
                report.Note($"AcroForm fields not generated: {ex.Message}");
                taken.Clear();
                generated = 0;
            }
        }
        writer.Finish(taken.Contains);
        return (fields, generated);
    }

    /// <summary>
    /// #2029 (XFA Phase 3 S2): lay a filled form out again after its datasets changed, updating the pages
    /// IN PLACE. Called by <see cref="XfaDynamicFill"/> only, through the same pipeline as
    /// <see cref="ApplyXfaLayout"/>: the template is merged afresh with the stored datasets (a remerge,
    /// XFA 3.3 p214), the scripts run as they do on open, and the pages are
    /// paginated. Then each page dictionary both layouts share is kept (outlines, links and user
    /// annotations keep pointing at it) and gets new <c>/Contents</c>, <c>/Resources</c> and generated
    /// widgets; extra pages are appended or trailing ones removed. User annotations stay on their page
    /// index (decision 13 of docs/architecture/xfa-rendering.md).
    /// </summary>
    /// <remarks>
    /// Refused, with the document unchanged, when the pages are not the ones the layout wrote (a page
    /// added, removed, reordered or rotated since), when the page count would change while a page carries
    /// a user annotation, or when the layout fails. The replaced content streams, widgets and appearance
    /// streams become unreachable and the save drops them; removed widgets are recorded with the #2012
    /// save cut too.
    /// </remarks>
    /// <param name="eventScripts">Event scripts changed the form first. When a limit ends the scripts, the
    /// layout is refused with <see cref="XfaScriptsEndedException"/>, for the caller to drop those changes.</param>
    /// <exception cref="InvalidOperationException">The re-layout was refused or failed; the reason is the message.</exception>
    internal static IReadOnlyList<string> Relayout(PdfDocument document, XfaFillSession session,
        CancellationToken cancellationToken = default, bool eventScripts = false)
    {
        if ((session.Copy is { } known ? known.PagesProblem : PagesProblem(document)) is { } changed)
            throw new InvalidOperationException($"the form cannot be laid out again: {changed}");

        var budget = new XfaBudget(session.Options.TimeLimit, cancellationToken, session.Scripts);
        var report = new XfaReport();
        Computed? computed = null;
        var reason = "";
        if (!budget.Scripts.MayRun()
            || !TryCompute(document, session.Options, session.Presence, session.Libraries, budget, session.Copy, lastResults: null, out report, out computed, out reason)
            || budget.Scripts.Ended != null)
        {
            // Half of the scripts' results are worse than the ones from before: show those with the new value.
            if (budget.Scripts.Ended is { } ended)
            {
                if (eventScripts)
                    throw new XfaScriptsEndedException(ended);
                if (!TryCompute(document, session.Options, session.Presence, session.Libraries, budget, session.Copy, lastResults: session.Form, out report, out computed, out reason))
                    throw new InvalidOperationException($"the form could not be laid out again: {reason}");
                report.Note($"{XfaReport.LimitNote} {ended}. What they work out may be out of date");
            }
            else
            {
                throw new InvalidOperationException($"the form could not be laid out again: {reason}");
            }
        }

        if (session.Copy is { } copy)
        {
            if (computed!.Pages.Count != copy.PageCount && copy.AnnotatedPage is { } annotated)
                throw new InvalidOperationException(PageCountRefusal(computed.Pages.Count, copy.PageCount, annotated));
            copy.Computed = computed;
            copy.Report = report;
            session.Update(computed.Form, session.Fields);
            session.Libraries = computed.Libraries;
            session.TakeCalculationProblems(report.CalculationProblems);
            return report.Notes;
        }
        return WritePages(document, session, computed!, report, budget);
    }

    /// <summary>Why the form can't be laid out again on these pages: they are not the ones the layout wrote. Null when they are.</summary>
    internal static string? PagesProblem(PdfDocument document)
    {
        for (int i = 0; i < document.PageCount; i++)
        {
            var page = document.Pages[i];
            if (!IsMarked(document, page)
                || XfaWidgetWriter.Record(document, page) is not { } record
                || document.Resolve(record.GetOptional(XfaWidgetWriter.PageOrdinalKey) ?? PdfNull.Instance) is not PdfInteger { Value: var ordinal }
                || ordinal != i)
            {
                return "pages were added, removed or reordered since excise laid it out.";
            }
            if (document.Resolve(page.Dictionary.GetOptional("Rotate") ?? PdfNull.Instance) is PdfObject rotate
                && rotate.TryGetNumber(out var degrees) && degrees % 360 != 0)
            {
                return $"page {i + 1} was rotated since excise laid it out.";
            }
        }
        return null;
    }

    /// <summary>The first page, from 1, with an annotation that is not one of the form's fields; null when there is none.</summary>
    internal static int? AnnotatedPage(PdfDocument document)
    {
        var pages = document.Pages.ToList();
        var generatedWidgets = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var page in pages)
            generatedWidgets.UnionWith(XfaWidgetWriter.GeneratedWidgets(document, page));
        for (int i = 0; i < pages.Count; i++)
        {
            if (document.Resolve(pages[i].Dictionary.GetOptional("Annots") ?? PdfNull.Instance) is PdfArray annots
                && annots.Any(a => document.Resolve(a) is not PdfDictionary d || !generatedWidgets.Contains(d)))
            {
                return i + 1;
            }
        }
        return null;
    }

    private static string PageCountRefusal(int count, int before, int page) =>
        $"the form would now take {count} page(s) instead of {before}, and page {page} carries an " +
        "annotation that is not part of the form, which could not be kept on its page.";

    /// <summary>The second half of <see cref="Relayout"/>: put a finished layout on the document's pages. Runs no script.</summary>
    internal static IReadOnlyList<string> WritePages(
        PdfDocument document, XfaFillSession session, Computed computed, XfaReport report, XfaBudget budget)
    {
        var options = session.Options;
        var existing = document.Pages.ToList();
        int newCount = computed.Pages.Count;
        if (newCount != existing.Count && AnnotatedPage(document) is { } page)
            throw new InvalidOperationException(PageCountRefusal(newCount, existing.Count, page));

        // Everything a failure must put back: each page's own entries, and the field tree.
        var pageEntries = existing.Select(p => p.Dictionary.Select(kv => (kv.Key, kv.Value)).ToList()).ToList();
        var acroForm = document.Resolve(document.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance) as PdfDictionary;
        var fieldsEntry = acroForm?.GetOptional("Fields");

        var writer = new XfaPdfWriter(document, budget, report, options.ImageDecoder, options.EmitWidgets);
        try
        {
            XfaWidgetWriter.DetachGenerated(document);
            var written = writer.Write(computed.Pages, existing.Take(Math.Min(existing.Count, newCount)).ToList());
            MarkAll(written);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            writer.Abandon();
            while (document.PageCount > existing.Count)
                document.Pages.RemoveAt(document.PageCount - 1);
            for (int i = 0; i < existing.Count; i++)
            {
                var dict = existing[i].Dictionary;
                foreach (var key in dict.Keys.ToList())
                    dict.Remove(key);
                foreach (var (key, value) in pageEntries[i])
                    dict[key] = value;
            }
            if (acroForm != null && fieldsEntry != null)
                acroForm["Fields"] = fieldsEntry;
            if (ex is not XfaLayoutException)
                throw;
            throw new InvalidOperationException($"the form could not be laid out again: {ex.Message}", ex);
        }

        // Trailing pages the new layout no longer uses (none carries a user annotation, checked above).
        // Removed before the field map so it sees the final page list; their records go with them.
        for (int i = existing.Count - 1; i >= newCount; i--)
            document.Pages.RemoveAt(i);

        var (fields, _) = FinishPages(document, computed, writer, options, session.Presence, budget, report);
        session.Update(computed.Form, fields);
        session.Libraries = computed.Libraries;
        session.TakeCalculationProblems(report.CalculationProblems);
        return report.Notes;
    }

    /// <summary>
    /// Give <paramref name="worked"/>, a document that stands in for <paramref name="document"/>, its pages without anything
    /// on them, so that <see cref="WritePages"/> can write there on another thread (#2925): the pages under the same numbers,
    /// and new objects under numbers this document has not come to. False when the pages need something else of the document.
    /// </summary>
    internal static bool StandIn(PdfDocument document, PdfDocument worked)
    {
        // A picture linked by name is in the document.
        if (document.Resolve(document.Catalog.GetOptional("Names") ?? PdfNull.Instance) is PdfDictionary names && names.ContainsKey("XFAImages")
            || document.Pages.Any(p => p.Reference is not { Generation: 0 }))
        {
            return false;
        }
        worked.ReserveObjectNumbersBelow(document.NextFreeObjectNumber);
        var kids = new PdfArray();
        var tree = new PdfDictionary { ["Type"] = new PdfName("Pages"), ["Kids"] = kids, ["Count"] = new PdfInteger(document.PageCount) };
        var root = worked.AddIndirectObject(tree);
        worked.Catalog["Pages"] = root;
        foreach (var page in document.Pages)
        {
            var reference = page.Reference!;
            worked.AddIndirectObject(reference.ObjectNum, new PdfDictionary { ["Type"] = new PdfName("Page"), ["Parent"] = root });
            kids.Add(reference);
        }
        worked.ShareDrawnImages(document.DrawnImages());
        worked.XfaFallbackEmbedding = new XfaFallbackEmbedding(worked, beside: true);
        return true;
    }

    /// <summary>
    /// Put the pages written on a stand-in (<see cref="StandIn"/>) in the document. Its objects from
    /// <paramref name="first"/> up are moved, not copied. False, with nothing done, when this document has used those numbers since.
    /// </summary>
    internal static bool TakePages(PdfDocument document, PdfDocument worked, int first)
    {
        if (document.NextFreeObjectNumber > first)
            return false;
        int before = document.PageCount;
        if (worked.PageCount != before && AnnotatedPage(document) is { } annotated)
            throw new InvalidOperationException(PageCountRefusal(worked.PageCount, before, annotated));

        XfaWidgetWriter.DetachGenerated(document);
        var pages = worked.Pages.Select(p => p.Dictionary).ToList();
        document.TakeObjects(worked, first, worked.NextFreeObjectNumber);
        for (int i = 0; i < pages.Count; i++)
        {
            var page = i < before ? document.Pages[i] : document.Pages.AddBlank();
            XfaPdfWriter.Clear(page);
            foreach (var (key, value) in pages[i])
            {
                if (key.Value is not ("Type" or "Parent" or "Annots"))
                    page.Dictionary[key] = value;
            }
            page.InvalidateTextExtractionCache();
        }
        for (int i = before - 1; i >= pages.Count; i--)
            document.Pages.RemoveAt(i);
        XfaWidgetWriter.Take(document, worked);
        document.TakeDrawnImages(worked);
        (document.XfaFallbackEmbedding ??= new XfaFallbackEmbedding(document)).Take(worked.XfaFallbackEmbedding!);
        return true;
    }

    /// <summary>
    /// True when excise generated pages of this document from its XFA form
    /// (at least one page carries the marker) and the XFA form is still
    /// present. Such a document is never laid out again: pages the user added
    /// after the layout would otherwise be replaced on the next open.
    /// </summary>
    public static bool HasXfaLayoutPages(this PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.PageCount == 0 || !HasXfaEntry(document))
            return false;

        foreach (var page in document.Pages)
        {
            if (IsMarked(document, page))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Remove the XFA form: <c>/AcroForm /XFA</c>, the catalog's
    /// <c>/NeedsRendering</c>, and the packet streams themselves once nothing
    /// else references them. The pages are unchanged. Returns true when
    /// anything was removed.
    /// </summary>
    /// <remarks>
    /// On a document whose pages excise generated from the XFA form, the
    /// packet restates everything on those pages; redaction calls this so a
    /// viewer cannot regenerate the redacted values from it.
    /// </remarks>
    public static bool RemoveXfaForm(this PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        bool changed = document.Catalog.Remove("NeedsRendering");
        if (document.Resolve(document.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance) is not PdfDictionary acroForm
            || acroForm.GetOptional("XFA") is not { } xfa)
        {
            return changed;
        }

        var packetObjects = new HashSet<int>();
        if (xfa is PdfReference direct)
            packetObjects.Add(direct.ObjectNum);
        if (document.Resolve(xfa) is PdfArray array)
        {
            foreach (var item in array)
            {
                if (item is PdfReference r)
                    packetObjects.Add(r.ObjectNum);
            }
        }

        acroForm.Remove("XFA");

        // The writer saves only objects reachable from the trailer; freeing the
        // packet streams nothing else references also drops them from the
        // in-memory table, so no later reader of the store finds them.
        var reachable = document.ComputeReachableObjects();
        foreach (var objectNumber in packetObjects)
        {
            if (!reachable.Contains(objectNumber))
                document.RemoveObject(objectNumber);
        }
        return true;
    }

    /// <summary>
    /// The redaction rule for XFA documents, run by the engine at the start of every redaction
    /// (<c>RedactArea</c>/<c>RedactAreas</c> and their report variants, <c>RedactText</c>), before
    /// anything reads or rewrites page content. Two steps, in this order:
    /// <list type="number">
    /// <item>Decision 17 (#2028, moved into the engine by #2037): the AcroForm widgets the layout
    /// generated are baked into their pages and removed with their fields
    /// (<see cref="FlattenGeneratedXfaFields"/>). This runs FIRST, so the stamped appearance glyphs
    /// are ordinary page content that the glyph-level pipeline then removes; a flatten after the
    /// removal would put the value back. It runs whether or not <c>/XFA</c> is still present: a
    /// laid-out copy whose XFA was removed still carries the widgets. On a document with no
    /// generated widget it reads one <c>/PieceInfo</c> entry per page and writes nothing.</item>
    /// <item>Decision 5: the XFA packet goes, whatever the caller's carrier scope.</item>
    /// </list>
    /// Returns the carrier-row texts, flatten first, empty when neither step applied. Each row is
    /// also recorded on the document's redaction ledger for reports that run afterwards.
    /// </summary>
    /// <remarks>
    /// <para>#1547 phase 2 applied decision 5 to forms excise laid out itself. #1574
    /// extends it to every document with <c>/AcroForm /XFA</c>: a static XFA
    /// form restates each field value in its <c>datasets</c> packet, Acrobat
    /// merges those values back onto the page when it opens the file, and an
    /// area redaction has no term to scrub them by. A static form keeps its
    /// AcroForm fields, which every non-XFA viewer already uses, so what is
    /// lost is the XFA behaviour (scripts, dynamic layout) in Acrobat.</para>
    /// </remarks>
    internal static IReadOnlyList<string> RemoveXfaFormForRedaction(PdfDocument document)
    {
        var rows = new List<string>(2);
        if (HasXfaEntry(document) || document.Pages.Any(p => GeneratedXfaWidgets(p).Count > 0))
            document.RedactionLedger.RestatedXfaValues.AddRange(RestatedFieldValues.Read(document));
        if (FlattenGeneratedXfaFields(document) is { } flattened)
            rows.Add(flattened);
        // A guess at a removed value can be checked against the hash, and area redaction keeps /PieceInfo.
        if (XfaWidgetWriter.RemoveDatasetsHash(document))
        {
            const string hashRow = "hash of the XFA form data (removed)";
            document.RedactionLedger.RecordXfaRemoval(hashRow);
            rows.Add(hashRow);
        }

        if (!HasXfaEntry(document))
            return rows;

        var kind = document.HasXfaLayoutPages()
            ? "the form excise laid out into these pages"
            : document.DetectXfaForm() == PdfXfaFormKind.Static
                ? "static XFA form; the AcroForm fields remain"
                : "dynamic XFA form excise did not lay out; only the pages already in the file remain";
        if (!document.RemoveXfaForm())
            return rows;

        var row = $"/XFA ({kind}; removed whole)";
        // The layout it filled is gone, and the session holds every value of it.
        document.XfaFillSession = null;
        document.RedactionLedger.RecordXfaRemoval(row);
        rows.Add(row);
        return rows;
    }

    /// <summary>The start of <see cref="FlattenGeneratedXfaFields"/>'s report row ("generated XFA fields flattened (...)").</summary>
    internal const string GeneratedFieldsFlattenedRow = "generated XFA fields flattened";

    /// <summary>
    /// Decision 17 (#2028): bake the AcroForm widgets the layout generated into their pages and remove
    /// them and their fields, before a redaction runs. Hidden and duplicate (<c>match="global"</c>)
    /// generated widgets would otherwise keep a value an area redaction removed from the visible field.
    /// The redaction engine calls it through <see cref="RemoveXfaFormForRedaction"/> at the start of
    /// every redaction (#2037), so no caller can skip it; <c>/XFA</c> stays for decision 5, which runs
    /// next. Returns the report row ("generated XFA fields flattened ...") and, with
    /// <paramref name="forRedaction"/>, records it with the document's XFA removals; null when the
    /// document carries no generated widget (a second call finds nothing). The flattened-copy paths
    /// (GUI Save Flattened Copy, <c>fill-form --flatten</c>) call it with
    /// <paramref name="forRedaction"/> false before <see cref="PdfDocument.FlattenAcroForm"/>.
    /// </summary>
    internal static string? FlattenGeneratedXfaFields(PdfDocument document, bool forRedaction = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        // No /XFA gate: a laid-out copy whose XFA was removed (RemoveXfaForm) still carries the widgets.
        int count = XfaWidgetWriter.Flatten(document);
        if (count == 0)
            return null;
        var row = $"{GeneratedFieldsFlattenedRow} ({count} widget{(count == 1 ? string.Empty : "s")} baked into the page content"
            + (forRedaction ? " before redaction)" : ")");
        if (forRedaction)
            document.RedactionLedger.RecordXfaRemoval(row);
        return row;
    }

    /// <summary>
    /// The AcroForm widgets the layout generated on <paramref name="page"/> (#2028), from the page's
    /// record. The form overlay offers the ones this session can fill (#2030,
    /// <c>XfaDynamicFill.OffersInput</c>).
    /// </summary>
    internal static IReadOnlySet<PdfDictionary> GeneratedXfaWidgets(PdfPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return new HashSet<PdfDictionary>(XfaWidgetWriter.GeneratedWidgets(page.Document, page), ReferenceEqualityComparer.Instance);
    }

    /// <summary>
    /// #2024, decision 19: every save of a laid-out dynamic form strips the form's certification
    /// (<c>/Perms</c> DocMDP and UR3, the signatures they name, <c>/Legal</c>) and records it. The
    /// pages excise wrote are not the bytes the author signed, and a full rewrite voids every
    /// <c>/ByteRange</c> anyway; a copy that still names the signatures claims a certification it
    /// does not have, and Acrobat then ignores the XFA form. Registered after the #2012 page cut,
    /// so the certification field whose widget sat on a placeholder page is already pruned when the
    /// strip runs. Returns whether the document is certified now.
    /// </summary>
    private static bool StripCertificationOnSave(PdfDocument document)
    {
        CertificationStripper.StripOnEverySave(document);
        return CertificationStripper.HasCertification(document);
    }

    /// <summary>SHA-256 of the datasets packet as parsed (no formatting), recorded with the widgets (#2028).</summary>
    private static string DatasetsHash(XElement? datasets)
    {
        var text = datasets?.ToString(SaveOptions.DisableFormatting) ?? string.Empty;
        return "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private static XfaLayoutResult Failed(PdfDocument document, string reason, XfaReport report, XfaBudget budget)
        => new()
        {
            Status = XfaLayoutStatus.Failed,
            PageCount = document.PageCount,
            FailureReason = reason,
            TimedOut = budget.TimedOut,
            Omissions = report.Notes,
            ScriptsNotRun = new Dictionary<string, int>(report.ScriptEvents),
        };

    private static bool NeedsRendering(PdfDocument document)
        => document.Catalog.GetOptional("NeedsRendering") is { } value
           && document.Resolve(value) is PdfBoolean { Value: true };

    internal static bool HasXfaEntry(PdfDocument document)
        => document.Resolve(document.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance) is PdfDictionary acroForm
           && acroForm.GetOptional("XFA") != null;

    private static void Mark(PdfPage page, PdfString stamp)
    {
        var data = new PdfDictionary();
        data["LastModified"] = stamp;
        var privateData = new PdfDictionary();
        privateData.SetBool(MarkerKey, true);
        data["Private"] = privateData;

        var pieceInfo = new PdfDictionary();
        pieceInfo[PieceInfoOwner] = data;
        page.Dictionary["PieceInfo"] = pieceInfo;
        page.Dictionary["LastModified"] = stamp;
    }

    private static bool IsMarked(PdfDocument document, PdfPage page)
    {
        if (document.Resolve(page.Dictionary.GetOptional("PieceInfo") ?? PdfNull.Instance) is not PdfDictionary pieceInfo
            || document.Resolve(pieceInfo.GetOptional(PieceInfoOwner) ?? PdfNull.Instance) is not PdfDictionary data
            || document.Resolve(data.GetOptional("Private") ?? PdfNull.Instance) is not PdfDictionary privateData)
        {
            return false;
        }
        return document.Resolve(privateData.GetOptional(MarkerKey) ?? PdfNull.Instance) is PdfBoolean { Value: true };
    }

    /// <summary>The keys excise writes under a page's <c>/PieceInfo /Excise /Private</c>: the marker and the widget record.</summary>
    private static readonly string[] RecordKeys =
    {
        MarkerKey, XfaWidgetWriter.WidgetsKey, XfaWidgetWriter.PageOrdinalKey, XfaWidgetWriter.EngineKey, XfaWidgetWriter.DatasetsHashKey,
        XfaWidgetWriter.PresenceKey,
    };

    /// <summary>
    /// #2038: a page's <c>/PieceInfo</c> rebuilt with excise's own entry only, holding only the keys
    /// excise writes (<c>/LastModified</c>, and under <c>/Private</c> the decision-4 marker and the
    /// decision-11 widget record); null when the page carries none of them. Reduce File Size removes
    /// other applications' private data (§14.5) and keeps this: without the marker the optimized copy
    /// of a laid-out form is laid out again on reopen, and without the record decision 17's flatten
    /// finds no generated widget to flatten before a redaction. None of the kept values is user text:
    /// widget references, two integers, a boolean, a date, the names of parts of the form a script showed or
    /// hid, and a digest of the datasets packet, which the copy keeps in <c>/XFA</c> anyway. <paramref name="droppedAny"/> says whether anything of
    /// <paramref name="pieceInfo"/> was left out.
    /// </summary>
    internal static PdfDictionary? KeepOwnPieceInfo(PdfDocument document, PdfDictionary pieceInfo, out bool droppedAny)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(pieceInfo);
        droppedAny = true;
        if (document.Resolve(pieceInfo.GetOptional(PieceInfoOwner) ?? PdfNull.Instance) is not PdfDictionary data
            || document.Resolve(data.GetOptional("Private") ?? PdfNull.Instance) is not PdfDictionary privateData)
        {
            return null;
        }

        var keptPrivate = new PdfDictionary();
        foreach (var key in RecordKeys)
        {
            if (privateData.GetOptional(key) is { } value)
                keptPrivate[key] = value;
        }
        if (keptPrivate.Count == 0)
            return null;

        var keptData = new PdfDictionary();
        if (data.GetOptional("LastModified") is { } lastModified)
            keptData["LastModified"] = lastModified;
        keptData["Private"] = keptPrivate;

        var kept = new PdfDictionary();
        kept[PieceInfoOwner] = keptData;
        droppedAny = pieceInfo.Count != kept.Count || data.Count != keptData.Count || privateData.Count != keptPrivate.Count;
        return kept;
    }

    private static List<XfaPageArea> ReadPageAreas(
        XElement root, XfaMerge merge, XfaLayout layout, XfaBudget budget, XfaReport report, Action<XfaFormNode, int>? runScripts)
    {
        var pageSet = root.Child("pageSet")
            ?? root.Descendants(root.Name.Namespace + "pageSet").FirstOrDefault();

        var result = new List<XfaPageArea>();
        if (pageSet != null)
        {
            foreach (var area in pageSet.Descendants(root.Name.Namespace + "pageArea"))
            {
                budget.Tick();
                result.Add(ReadPageArea(area, merge, layout, report, runScripts));
            }
        }

        if (result.Count == 0)
        {
            report.Note("no page area: US Letter assumed");
            var letter = new XElement(root.Name.Namespace + "pageArea");
            result.Add(ReadPageArea(letter, merge, layout, report, null));
        }
        return result;
    }

    private static XfaPageArea ReadPageArea(
        XElement area, XfaMerge merge, XfaLayout layout, XfaReport report, Action<XfaFormNode, int>? runScripts)
    {
        var (width, height) = MediumSize(area.Child("medium"));

        var contentAreas = new List<XfaRect>();
        var contentAreaElements = new List<XElement>();
        foreach (var ca in area.ChildrenNamed("contentArea"))
        {
            if (ca.TakesNoSpace())
                continue;
            var w = ca.Measure("w") ?? width;
            var h = ca.Measure("h") ?? height;
            if (w <= 0 || h <= 0)
                continue;
            contentAreas.Add(new XfaRect(ca.Measure("x") ?? 0, ca.Measure("y") ?? 0, w, h));
            contentAreaElements.Add(ca);
        }
        if (contentAreas.Count == 0)
        {
            report.Note("page area without a content area: the whole page is used");
            contentAreas.Add(new XfaRect(0, 0, width, height));
        }

        var fixedNode = merge.MergePageArea(area);
        var fixedBox = fixedNode.Children.Count == 0 ? null : layout.Build(fixedNode, width);

        var occur = area.Child("occur");
        return new XfaPageArea
        {
            Element = area,
            Width = width,
            Height = height,
            ContentAreas = contentAreas,
            ContentAreaElements = contentAreaElements,
            Fixed = fixedBox,
            FixedOn = fixedBox == null || runScripts == null || !XfaScripts.HasPageScripts(area) ? null : page =>
            {
                var node = merge.MergePageArea(area, again: true);
                runScripts(node, page);
                return layout.Build(node, width);
            },
            MaxOccur = occur == null ? -1 : occur.IntAttr("max", -1),
        };
    }

    /// <summary>Page size from <c>&lt;medium&gt;</c> (XFA 3.3 "medium": short × long, portrait unless landscape).</summary>
    private static (double Width, double Height) MediumSize(XElement? medium)
    {
        var (shortSide, longSide) = medium.AttrOr("stock", "letter").ToLowerInvariant() switch
        {
            "legal" => (612.0, 1008.0),
            "a4" => (595.28, 841.89),
            "a3" => (841.89, 1190.55),
            "a5" => (419.53, 595.28),
            "ledger" or "tabloid" => (792.0, 1224.0),
            "executive" => (522.0, 756.0),
            _ => (612.0, 792.0),
        };

        if (medium.Measure("short") is double s && s > 0)
            shortSide = s;
        if (medium.Measure("long") is double l && l > 0)
            longSide = l;
        shortSide = Math.Clamp(shortSide, 1, 14400);
        longSide = Math.Clamp(longSide, 1, 14400);

        return medium.AttrOr("orientation", "portrait") == "landscape"
            ? (longSide, shortSide)
            : (shortSide, longSide);
    }
}
