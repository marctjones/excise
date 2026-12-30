using System.Xml;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;

namespace Excise.Xfa;

/// <summary>
/// Keeps the XFA datasets of a STATIC XFA form consistent with the AcroForm
/// field values (#2013, slice S4 of #1547 Phase 3). Called by
/// <see cref="PdfFieldFilling.SetValue"/>, the one API every fill path uses
/// (<c>excise fill-form</c>, Save, the GUI form overlay).
/// </summary>
/// <remarks>
/// <para><b>Why.</b> ISO 32000-2 Annex K.2: a writer that modifies a PDF with
/// an XFA entry shall keep the XFA field values consistent with the AcroForm
/// fields' <c>/V</c>. An XFA processor reopens the form by merging the
/// template with the datasets (XFA 3.3 ch. 4 "Basic Data Binding", p171; Adobe
/// implementation ch. 28, p1263), so a stale datasets packet shows the old
/// value and keeps it in the file.</para>
/// <para><b>Field to data node.</b> A static (XFAF) form's AcroForm field name
/// is the XFA-SOM path of its template field, each segment indexed among
/// same-named siblings (XFA 3.3 "Field Names", p72-74). The path is resolved
/// in the MERGED form (<see cref="XfaMerge"/>), not the template or the
/// <c>/T</c> chain: the IRS W-9 puts every field of the transparent
/// <c>Page1</c> subform (<c>bind match="none"</c>) directly under the record,
/// and its seven <c>c1_1</c> boxes are <c>match="global"</c> to ONE data
/// node.</para>
/// <para><b>What is written.</b> The value is written eagerly into the
/// datasets stream, so every later save, scrub or redaction sees the current
/// bytes; only the datasets stream (and a non-empty <c>form</c> packet, see
/// <see cref="XfaDatasetSnapshot"/>) changes. Dynamic forms
/// (<see cref="PdfXfaFormKind.Dynamic"/>) are out of scope and untouched.</para>
/// <para><b>Redaction.</b> Any redaction removes the whole XFA form
/// (decision 5 of #1547); after that there is no datasets packet to write and
/// this is a no-op.</para>
/// <para>Path resolve is <see cref="XfaSyncPaths"/>, the dataset write is
/// <see cref="XfaDatasetWriter"/>, and the packet save is
/// <see cref="XfaDatasetSnapshot"/>. This type decides that a fill of a static
/// form writes, and reports what could not be written.</para>
/// </remarks>
internal sealed class XfaStaticDataSync
{
    private readonly List<string> _notes = new();
    private XfaDatasetSnapshot? _snapshot;
    private PdfObject? _classifiedXfa;
    private bool _classifiedStatic;

    /// <summary>
    /// What could not be written, one line each (deduplicated): a field the
    /// template does not name, a binding excise cannot create, a malformed
    /// packet. Each one means that field's datasets value may still be stale.
    /// </summary>
    public IReadOnlyList<string> Notes => _notes;

    /// <summary>The <see cref="Notes"/> about an older value that stays: the others tell how a value was written.</summary>
    internal IEnumerable<string> NotUpdated => _notes.Where(note =>
        note.Contains(" not updated", StringComparison.Ordinal) || note.EndsWith("left as it is.", StringComparison.Ordinal));

    /// <summary>
    /// Refuse a value XML 1.0 cannot carry (control characters, lone
    /// surrogates) BEFORE the field changes, the way #1671 refuses a value the
    /// widget font cannot draw: writing it to <c>/V</c> but not to the
    /// datasets would break the K.2 consistency this class exists for.
    /// </summary>
    internal static void EnsureValueWritable(PdfDocument document, string? value, string fieldName)
    {
        if (value == null || !MayCarryStaticXfa(document))
            return;
        try
        {
            XmlConvert.VerifyXmlChars(value);
        }
        catch (XmlException)
        {
            throw new ArgumentException(
                $"Field '{fieldName}' belongs to an XFA form, whose data is XML; the value contains a " +
                "character XML cannot carry (a control character or an unpaired surrogate).",
                nameof(value));
        }
    }

    /// <summary>
    /// Write <paramref name="value"/> (null = cleared) into the data node of <paramref name="field"/>.
    /// Returns the OTHER AcroForm check boxes this changed: those bound to the same data node
    /// (#2285), each with the value it held before.
    /// </summary>
    internal static IReadOnlyList<PdfFieldLinkedChange> Apply(PdfDocument document, PdfField field, string? value)
    {
        if (!MayCarryStaticXfa(document))
            return Array.Empty<PdfFieldLinkedChange>();
        var sync = document.XfaStaticDataSync ??= new XfaStaticDataSync();
        return sync.ApplyCore(document, field, value);
    }

    /// <summary>
    /// The cheap gate: an <c>/AcroForm /XFA</c> entry and no catalog
    /// <c>/NeedsRendering true</c>. The full static/dynamic classification
    /// runs once per XFA object after this passes.
    /// </summary>
    private static bool MayCarryStaticXfa(PdfDocument document)
    {
        if (!XfaXmlCarrier.TryGetXfa(document, out _, out _))
            return false;
        return !(document.Catalog.GetOptional("NeedsRendering") is { } needsRendering
                 && document.Resolve(needsRendering) is PdfBoolean { Value: true });
    }

    private IReadOnlyList<PdfFieldLinkedChange> ApplyCore(PdfDocument document, PdfField field, string? value)
    {
        var none = Array.Empty<PdfFieldLinkedChange>();
        if (!XfaXmlCarrier.TryGetXfa(document, out _, out var xfaEntry))
            return none;
        var xfa = document.Resolve(xfaEntry);

        if (!ReferenceEquals(_classifiedXfa, xfa))
        {
            _classifiedXfa = xfa;
            _classifiedStatic = document.DetectXfaForm() == PdfXfaFormKind.Static;
        }
        if (!_classifiedStatic)
            return none;
        // #2024, decision 12: a filled save strips the certification and says so. Any fill of a
        // static XFA form counts, including one whose datasets value could not be written: the
        // field's /V changed and the full rewrite voids the signatures either way.
        Excise.Core.Document.Signing.CertificationStripper.StripOnEverySave(document);

        if (_snapshot == null || !_snapshot.IsCurrent(document))
        {
            _snapshot = XfaDatasetSnapshot.TryBuild(document, xfa, out var reason);
            if (_snapshot == null)
            {
                Note($"XFA datasets not updated for '{field.FullName}': {reason}");
                return none;
            }
        }

        var chain = XfaSyncPaths.ResolveStaticField(_snapshot.Form, field.FullName, out var ambiguous);
        if (chain == null)
        {
            Note(ambiguous
                ? $"XFA datasets not updated for '{field.FullName}': its #class index names a different template " +
                  "object counted among all siblings of the class (XFA 3.3 p96) than among the nameless ones."
                : $"XFA datasets not updated for '{field.FullName}': no XFA template field has that SOM name.");
            return none;
        }

        var writer = new XfaDatasetWriter(_snapshot, chain, Note);
        bool changed;
        try
        {
            changed = writer.Write(new XfaDatasetField(field.FullName, field.ButtonExportValues), value);
        }
        catch (XfaLayoutException ex)
        {
            Note($"XFA datasets not updated for '{field.FullName}': {ex.Message}");
            return none;
        }

        if (changed)
            _snapshot.Store(document, Note);
        return UpdateSharedCheckBoxes(document, writer);
    }

    /// <summary>
    /// #2285: check boxes bound to ONE data node (XFA 3.3 p191, <c>bind match="global"</c>: the W-9's
    /// seven <c>c1_1</c> boxes, on-values 1-7, off 0) are one value. The node now holds what the
    /// written box put there, so each other box bound to it is on exactly when the node holds ITS
    /// on-value, as an XFA processor shows them; their AcroForm <c>/V</c> and <c>/AS</c> follow, or
    /// a viewer that reads only AcroForm shows two boxes checked where the datasets hold one.
    /// </summary>
    private IReadOnlyList<PdfFieldLinkedChange> UpdateSharedCheckBoxes(PdfDocument document, XfaDatasetWriter writer)
    {
        var siblings = writer.SharedCheckSiblings();
        if (siblings.Count == 0)
            return Array.Empty<PdfFieldLinkedChange>();
        var form = document.GetAcroForm();
        if (form == null)
            return Array.Empty<PdfFieldLinkedChange>();
        var paths = XfaFormSom.Paths(_snapshot!.Form, new XfaBudget(XfaDatasetSnapshot.MergeTimeLimit, CancellationToken.None));
        var changes = new List<PdfFieldLinkedChange>();
        foreach (var (node, onValue, isOn) in siblings)
        {
            if (!paths.TryGetValue(node, out var path) || form.FindField(path) is not { FieldType: PdfFieldType.Button } sibling)
                continue;
            var exports = sibling.ButtonExportValues;
            var state = !isOn ? "Off"
                : exports.Contains(onValue) ? onValue
                : exports.Count == 1 ? exports[0]
                : null;
            if (state == null)
            {
                Note($"AcroForm field '{sibling.FullName}' not updated: it shares its XFA value with another box, " +
                     $"and none of its appearance states is the on-value '{onValue}'.");
                continue;
            }
            var old = sibling.Value;
            if (sibling.SetLinkedButtonState(state))
                changes.Add(new PdfFieldLinkedChange(sibling, old));
        }
        return changes;
    }

    /// <summary>
    /// #2029: write one value of a laid-out DYNAMIC form into its datasets, with the writer the static
    /// write-back uses (node creation along the normal and <c>dataRef</c> paths, p199; exclusion groups
    /// in either format; multi-select groups; <c>xsi:nil</c>), and store it with the form packet reset
    /// (decision 14, reported through <paramref name="note"/>). <paramref name="somPath"/> is a name the
    /// field map wrote, resolved strictly against a fresh merge of the stored datasets;
    /// <paramref name="value"/> is already the data text (null clears). Returns null when the datasets
    /// hold the value, else why not, with nothing stored.
    /// </summary>
    internal static string? WriteDynamic(PdfDocument document, string somPath, XfaNodeKind kind, string? value, Action<string> note)
    {
        if (!XfaXmlCarrier.TryGetXfa(document, out _, out var entry))
            return "the document has no XFA form.";
        var snapshot = XfaDatasetSnapshot.TryBuild(document, document.Resolve(entry), out var reason);
        if (snapshot == null)
            return reason;
        var chain = XfaSyncPaths.ResolveDynamicField(snapshot.Form, somPath);
        if (chain == null || chain[^1].Kind != kind)
            return "no field of the XFA template has that SOM name.";

        var refusals = new List<string>();
        bool changed;
        try
        {
            // A value kept as typed is stored, so it is no refusal; the caller has noted it (#2622).
            changed = new XfaDatasetWriter(snapshot, chain, refusals.Add, keptAsTyped: _ => { }).Write(new XfaDatasetField(somPath, Array.Empty<string>()), value);
        }
        catch (XfaLayoutException ex)
        {
            return ex.Message;
        }
        if (refusals.Count > 0)
            return refusals[0];
        if (changed)
            snapshot.Store(document, note);
        return null;
    }

    /// <summary>#2633: write data that no field shows, as a script changed it. Returns null when stored, else why not, with nothing stored.</summary>
    internal static string? WriteRecords(PdfDocument document, IReadOnlyList<XfaRecordChange> changes, Action<string> note)
    {
        if (!XfaXmlCarrier.TryGetXfa(document, out _, out var entry))
            return "the document has no XFA form.";
        if (XfaPackets.TryRead(document, out var packets, out _) && packets!.HasXmlSignature)
            return "the form carries an XML signature, whose signed data must not change (XFA 3.3 p559).";
        if (XfaDatasetSnapshot.TryBuild(document, document.Resolve(entry), out var reason) is not { } snapshot)
            return reason;
        foreach (var change in changes)
        {
            var node = change.Path.Aggregate(snapshot.DataRoot, (at, index) => at?.Elements().ElementAtOrDefault(index));
            if (node?.Name.LocalName != change.Name || (change.Value != null && node.HasElements))
                return $"the form's data has no place for '{change.Name}'.";
            try
            {
                XmlConvert.VerifyXmlChars((change.TypeName ?? "") + change.Value);
            }
            catch (XmlException)
            {
                return $"the value for '{change.Name}' has a character XML cannot carry.";
            }
            node.SetAttributeValue("typeName", change.TypeName);
            if (change.Value != null && change.Value != node.Value)
                node.Value = change.Value;
        }
        snapshot.Store(document, note);
        return null;
    }

    /// <inheritdoc cref="XfaRepeatingInstances.Write"/>
    internal static string? WriteInstances(PdfDocument document, IReadOnlyList<string> expressions, bool add, Action<string> note, bool byScript = false)
        => XfaRepeatingInstances.Write(document, expressions, add, note, byScript);

    /// <inheritdoc cref="XfaRepeatingInstances.Query"/>
    internal static bool QueryInstances(XfaFormNode form, string expression, out int count, out int min, out int max, out string? refusal)
        => XfaRepeatingInstances.Query(form, expression, out count, out min, out max, out refusal);

    /// <inheritdoc cref="XfaDatasetSnapshot.FindPacket"/>
    internal static PdfStream? FindPacket(PdfDocument document, PdfArray array, string name)
        => XfaDatasetSnapshot.FindPacket(document, array, name);

    private void Note(string line)
    {
        if (!_notes.Contains(line))
            _notes.Add(line);
    }
}
