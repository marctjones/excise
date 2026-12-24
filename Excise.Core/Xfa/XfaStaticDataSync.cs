using System.Text;
using System.Xml;
using System.Xml.Linq;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Primitives;

namespace Excise.Core.Xfa;

/// <summary>
/// Keeps the XFA datasets of a STATIC XFA form consistent with the AcroForm
/// field values (#2013, slice S4 of #1547 Phase 3). Called by
/// <see cref="PdfField.SetValue(string?)"/>, the one API every fill path uses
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
/// <see cref="ResetFormPacketStream"/>) changes. Dynamic forms
/// (<see cref="PdfXfaFormKind.Dynamic"/>) are out of scope and untouched.</para>
/// <para><b>Redaction.</b> Any redaction removes the whole XFA form
/// (decision 5 of #1547); after that there is no datasets packet to write and
/// this is a no-op.</para>
/// </remarks>
internal sealed class XfaStaticDataSync
{
    private const string DataNamespacePrefix = "http://www.xfa.org/schema/xfa-data/";
    private const string DefaultDataNamespace = "http://www.xfa.org/schema/xfa-data/1.0/";
    private const string FormNamespacePrefix = "http://www.xfa.org/schema/xfa-form/";
    private static readonly TimeSpan MergeTimeLimit = TimeSpan.FromSeconds(10);

    private readonly List<string> _notes = new();
    private Snapshot? _snapshot;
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
        Excise.Core.Signatures.CertificationStripper.StripOnEverySave(document);

        if (_snapshot == null || !_snapshot.IsCurrent(document))
        {
            _snapshot = Snapshot.TryBuild(document, xfa, out var reason);
            if (_snapshot == null)
            {
                Note($"XFA datasets not updated for '{field.FullName}': {reason}");
                return none;
            }
        }

        var chain = XfaFormSom.ResolveChainLenient(_snapshot.Form, field.FullName, out var ambiguous);
        if (chain == null)
        {
            Note(ambiguous
                ? $"XFA datasets not updated for '{field.FullName}': its #class index names a different template " +
                  "object counted among all siblings of the class (XFA 3.3 p96) than among the nameless ones."
                : $"XFA datasets not updated for '{field.FullName}': no XFA template field has that SOM name.");
            return none;
        }

        var writer = new Writer(_snapshot, chain, Note);
        bool changed;
        try
        {
            changed = writer.Write(new FieldRef(field.FullName, field.ButtonExportValues), value);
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
    private IReadOnlyList<PdfFieldLinkedChange> UpdateSharedCheckBoxes(PdfDocument document, Writer writer)
    {
        var siblings = writer.SharedCheckSiblings();
        if (siblings.Count == 0)
            return Array.Empty<PdfFieldLinkedChange>();
        var form = document.GetAcroForm();
        if (form == null)
            return Array.Empty<PdfFieldLinkedChange>();
        var paths = XfaFormSom.Paths(_snapshot!.Form, new XfaBudget(MergeTimeLimit, CancellationToken.None));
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
        var snapshot = Snapshot.TryBuild(document, document.Resolve(entry), out var reason);
        if (snapshot == null)
            return reason;
        var chain = XfaFormSom.ResolveChain(snapshot.Form, somPath);
        if (chain == null || chain[^1].Kind != kind)
            return "no field of the XFA template has that SOM name.";

        var refusals = new List<string>();
        bool changed;
        try
        {
            // A value kept as typed is stored, so it is no refusal; the caller has noted it (#2622).
            changed = new Writer(snapshot, chain, refusals.Add, keptAsTyped: _ => { }).Write(new FieldRef(somPath, Array.Empty<string>()), value);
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

    /// <summary>
    /// #2032: add one instance of a repeating subform of a laid-out DYNAMIC form for each of
    /// <paramref name="expressions"/> (after its last one), or remove each instance they name, as the
    /// instance manager's <c>addInstance</c> and <c>removeInstance</c> do (XFA 3.3 p786: never above
    /// <c>occur max</c> or below <c>min</c>). Every expression is resolved against the form as it is before
    /// the change, so two removals name the instances the form had, and all are checked before anything
    /// changes. The change is made in the datasets, which a merge reads the instances from: every
    /// instance is given an explicit data group (<c>xfa:dataNode="dataGroup"</c>, p149, so an empty one
    /// stays a group), and one is added after the last or the named one removed. The caller lays the form
    /// out again. Only a named subform that binds by name (<c>match="once"</c>) is managed: a nameless or
    /// <c>match="none"</c> one has no data to count its instances by, and a <c>global</c> or
    /// <c>dataRef</c> one does not own the data it binds. As for a fill, a form with an XML signature
    /// (p559) and a subform that is not open to the user (its own or an enclosing <c>access</c>, p727)
    /// are refused. Returns null when stored, else why not, with nothing stored.
    /// </summary>
    internal static string? WriteInstances(PdfDocument document, IReadOnlyList<string> expressions, bool add, Action<string> note)
    {
        if (!XfaXmlCarrier.TryGetXfa(document, out _, out var entry))
            return "the document has no XFA form.";
        if (XfaPackets.TryRead(document, out var packets, out _) && packets!.HasXmlSignature)
            return "the form carries an XML signature, whose signed data must not change (XFA 3.3 p559).";
        var snapshot = Snapshot.TryBuild(document, document.Resolve(entry), out var reason);
        if (snapshot == null)
            return reason;

        // Resolve and check every expression first: nothing changes unless all can be applied.
        var plans = new List<(string Expression, List<XfaFormNode> Chain, XfaFormNode? Target, List<XfaFormNode> Instances)>();
        foreach (var expression in expressions)
        {
            if (!ResolveInstances(snapshot.Form, expression, out var chain, out var target, out var instances))
                return $"'{expression}': no subform of the XFA form has that SOM name.";
            if (!add && target == null)
                return $"'{expression}': no instance of the subform has that SOM name.";

            if (UnmanagedReason(chain) is { } unmanaged)
                return $"'{expression}': {unmanaged}";
            if (!add && plans.Any(p => ReferenceEquals(p.Target, target)))
                return $"'{expression}': that instance is already removed by an earlier expression.";
            plans.Add((expression, chain, target, instances));
        }

        // One subform's instances are the same list for every expression that names them.
        foreach (var group in plans.GroupBy(p => p.Instances.Count == 0 ? (object)p.Chain[^1].Element : p.Instances[0]))
        {
            var first = group.First();
            int count = first.Instances.Count, changes = group.Count();
            var (min, max, _) = XfaMerge.Occur(first.Chain[^1].Element);
            if (add && max >= 0 && count + changes > max)
                return $"'{first.Expression}': it has {count} instance(s), and {count + changes} would be more than its occur max={max} allows.";
            if (!add && count - changes < min)
                return $"'{first.Expression}': it has {count} instance(s), and {count - changes} would be fewer than its occur min={min} allows.";
        }

        var refusals = new List<string>();
        var scopes = new List<XElement>();
        foreach (var plan in plans)
        {
            XElement? scope;
            try
            {
                scope = new Writer(snapshot, plan.Chain, refusals.Add).EnsureScope(new FieldRef(plan.Expression, Array.Empty<string>()));
            }
            catch (XfaLayoutException ex)
            {
                return ex.Message;
            }
            if (refusals.Count > 0)
                return refusals[0];
            if (scope == null)
                return "the form has no data record to hold its instances.";
            scopes.Add(scope);
        }

        for (int i = 0; i < plans.Count; i++)
        {
            var (_, chain, target, instances) = plans[i];
            var scope = scopes[i];
            var name = chain[^1].Element.Attr("name")!;
            var ns = Writer.ChildNamespace(scope);
            XElement NewGroup() => new(ns + name, new XAttribute(XName.Get("dataNode", DefaultDataNamespace), "dataGroup"));
            void Append(XElement group)
            {
                var last = scope.Elements().LastOrDefault(e => e.Name.LocalName == name);
                if (last != null)
                    last.AddAfterSelf(group);
                else
                    scope.Add(group);
            }

            // Instances the merge made up to occur min have no data group yet; they get one so that the
            // count survives the change (the merge makes max(data groups, min) instances).
            foreach (var instance in instances.Where(n => n.DataScope == null))
            {
                instance.DataScope = NewGroup();
                Append(instance.DataScope);
            }
            if (add)
                Append(NewGroup());
            else
                target!.DataScope!.Remove();
        }

        snapshot.Store(document, note);
        return null;
    }

    /// <summary>
    /// Why the instances of the subform at the end of <paramref name="chain"/> cannot be added or removed
    /// (<see cref="WriteInstances"/>); null when they can.
    /// </summary>
    private static string? UnmanagedReason(List<XfaFormNode> chain)
    {
        var element = chain[^1].Element;
        var match = BindMatch(element);
        if (string.IsNullOrEmpty(element.Attr("name")) || match == "none")
            return "the subform binds no data, so its instances cannot be added or removed.";
        if (match is "global" or "dataRef" || element.Attr("scope") == "none")
            return $"the subform binds its data with match=\"{match}\"{(element.Attr("scope") == "none" ? " and scope=\"none\"" : "")}, which excise does not add or remove instances of.";
        if (chain.Select(n => XfaFieldMap.AccessOf(n.Element)).Max() is var access && access != XfaAccess.Open)
            return $"its access is {access switch { XfaAccess.ReadOnly => "readOnly", XfaAccess.Protected => "protected", _ => "nonInteractive" }} (on the subform or an enclosing one, p727).";
        return null;
    }

    /// <summary>
    /// #2032: what <see cref="WriteInstances"/> would find for the repeating subform
    /// <paramref name="expression"/> names in <paramref name="form"/>, without changing anything: its
    /// instance count, its <c>occur</c> limits, and why its instances cannot be added or removed at all
    /// (null when they can; the XML signature is the caller's check). False when the expression names no
    /// subform. The app enables its row controls from this, so it never offers what the write refuses.
    /// </summary>
    internal static bool QueryInstances(XfaFormNode form, string expression, out int count, out int min, out int max, out string? refusal)
    {
        count = min = max = 0;
        refusal = null;
        if (!ResolveInstances(form, expression, out var chain, out _, out var instances))
            return false;
        count = instances.Count;
        (min, max, _) = XfaMerge.Occur(chain[^1].Element);
        refusal = UnmanagedReason(chain);
        return true;
    }

    /// <summary>
    /// The instances of the repeating subform <paramref name="expression"/> names, and the chain from the
    /// root to the instance it names (<paramref name="target"/>) or, when it names none, to a stand-in
    /// for the template subform. A subform with no instance (occur min 0, no data) has no node to name,
    /// so the last segment is also looked up among the template children of its parent, as its instance
    /// manager <c>_Name</c> is (XFA 3.3 p353), through subform sets, areas and nameless subforms (data
    /// transparent, p95).
    /// </summary>
    private static bool ResolveInstances(XfaFormNode form, string expression, out List<XfaFormNode> chain,
        out XfaFormNode? target, out List<XfaFormNode> instances)
    {
        target = null;
        instances = new List<XfaFormNode>();
        var found = XfaFormSom.ResolveChain(form, expression);
        if (found is { Count: >= 2 } && found[^1].Kind == XfaNodeKind.Subform)
        {
            chain = found;
            var named = found[^1];
            target = named;
            instances = found[^2].Children.Where(c => ReferenceEquals(c.Element, named.Element)).ToList();
            return true;
        }

        chain = new List<XfaFormNode>();
        int dot = expression.LastIndexOf('.');
        if (dot <= 0)
            return false;
        var segment = expression[(dot + 1)..];
        int bracket = segment.IndexOf('[');
        if (bracket >= 0)
            segment = segment[..bracket];
        segment = segment.TrimStart('_');
        var parents = XfaFormSom.ResolveChain(form, expression[..dot]);
        if (segment.Length == 0 || parents == null || !parents[^1].IsContainer)
            return false;

        var parent = parents[^1];
        var element = TemplateSubform(parent.Element, segment);
        if (element == null)
            return false;
        Collect(parent, element, instances);
        chain = parents.Append(new XfaFormNode(XfaNodeKind.Subform, element)).ToList();
        return true;

        static XElement? TemplateSubform(XElement container, string name)
        {
            foreach (var child in container.Elements())
            {
                switch (child.Name.LocalName)
                {
                    case "subform" when child.Attr("name") == name:
                        return child;
                    case "subform" when string.IsNullOrEmpty(child.Attr("name")):
                    case "subformSet":
                    case "area":
                        if (TemplateSubform(child, name) is { } inner)
                            return inner;
                        break;
                }
            }
            return null;
        }

        static void Collect(XfaFormNode node, XElement element, List<XfaFormNode> into)
        {
            foreach (var child in node.Children)
            {
                if (ReferenceEquals(child.Element, element))
                    into.Add(child);
                else if (child.Kind == XfaNodeKind.Area || (child.Kind == XfaNodeKind.Subform && string.IsNullOrEmpty(child.Element.Attr("name"))))
                    Collect(child, element, into);
            }
        }
    }

    private void Note(string line)
    {
        if (!_notes.Contains(line))
            _notes.Add(line);
    }

    // ---------------------------------------------------------------- writing

    /// <summary>The field a value is written for: its full name (for notes) and, for a radio field, its widgets' on states.</summary>
    private sealed record FieldRef(string FullName, IReadOnlyList<string> ButtonExportValues);

    /// <summary>Maps one AcroForm value onto the data nodes of one resolved field.</summary>
    private sealed class Writer
    {
        private readonly Snapshot _snapshot;
        private readonly List<XfaFormNode> _chain;
        private readonly Action<string> _note;
        private readonly Action<string> _keptAsTyped;
        private bool _changed;

        public Writer(Snapshot snapshot, List<XfaFormNode> chain, Action<string> note, Action<string>? keptAsTyped = null)
        {
            _snapshot = snapshot;
            _chain = chain;
            _note = note;
            _keptAsTyped = keptAsTyped ?? note;
        }

        private XfaFormNode Target => _chain[^1];

        public bool Write(FieldRef field, string? value)
        {
            var node = Target;
            switch (node.Kind)
            {
                case XfaNodeKind.Field when _chain.Count > 1 && XfaFieldMap.SelectsThroughGroup(_chain[^2])
                                            && UiKind(node.Element) == "checkButton":
                    WriteMemberThroughGroup(field, _chain[^2], node, value);
                    break;
                case XfaNodeKind.Field:
                    WriteField(field, node, value);
                    break;
                case XfaNodeKind.ExclGroup:
                    WriteExclGroup(field, node, value);
                    break;
                default:
                    _note($"XFA datasets not updated for '{field.FullName}': its SOM name points at a " +
                          $"{node.Element.Name.LocalName}, not a field.");
                    break;
            }
            return _changed;
        }

        private void WriteField(FieldRef field, XfaFormNode node, string? value)
        {
            var element = node.Element;
            var ui = UiKind(element);

            if (ui == "checkButton")
            {
                var on = XfaValues.OnValue(node);
                var off = XfaValues.OffValue(node);
                if (IsOff(value))
                {
                    // Several check boxes can share one data node (the W-9's
                    // seven c1_1 boxes, match="global", items 1..7 / 0). Turning
                    // one box off clears the node only when it holds THIS box's
                    // on value; otherwise another box owns the node.
                    var existing = FindData(node);
                    if (existing == null)
                        SetText(field, EnsureData(field, node), off);
                    else if (existing.Value == on)
                        SetText(field, existing, off);
                }
                else
                {
                    SetText(field, EnsureData(field, node), on);
                }
                return;
            }

            var text = value == null ? string.Empty : NormalizeNewlines(value);
            if (ui == "choiceList")
            {
                if (element.Child("ui")?.Child("choiceList")?.Attr("open") == "multiSelect")
                {
                    WriteMultiSelect(field, EnsureData(field, node), text);
                    return;
                }
                text = SaveValueFor(node, text);
            }
            else
            {
                text = BindLocal(field, element, text);
            }

            SetText(field, EnsureData(field, node), text, htmlValue: element.Child("value")?.Child("exData") != null);
        }

        /// <summary>
        /// #2035 item 4: a member of an exclusion group whose selection the group's own data value holds
        /// (the short format, p196) has no data node of its own. Creating one would turn the group into
        /// the long format on the next merge, so its selection is written through the group: on selects
        /// it, off clears the group only when this member is the selected one.
        /// </summary>
        private void WriteMemberThroughGroup(FieldRef field, XfaFormNode group, XfaFormNode member, string? value)
        {
            var on = XfaValues.OnValue(member);
            if (!IsOff(value) && value != XfaValues.OffValue(member))
            {
                WriteExclGroup(field, group, on);
                return;
            }
            if (group.BoundData != null && group.BoundData.Value == on)
                WriteExclGroup(field, group, null);
        }

        /// <summary>
        /// #2019: the data text for a field value. The datasets hold the bind picture's local form (XFA 3.3
        /// p176: on save "the bind picture is used in the reverse direction to convert the data from canonical
        /// format into local format"). A value already in that form stays; a canonical value is written through
        /// the picture (<see cref="XfaBindPicture.TryLocalize"/>). A value the picture cannot write, or a
        /// picture excise cannot apply, is written as typed and noted: it does not match the picture, so a
        /// reader takes it as canonical (p163 Rule 2) and the value is kept.
        /// </summary>
        private string BindLocal(FieldRef field, XElement element, string text)
        {
            if (text.Length == 0 || element.Child("bind")?.Child("picture") is not { } picture
                || string.IsNullOrWhiteSpace(picture.Value))
                return text;
            if (XfaBindPicture.TryCreate(element) is not { } bind)
            {
                _keptAsTyped($"XFA datasets for '{field.FullName}' hold the value as typed: its bind picture cannot be " +
                      $"applied ({XfaBindPicture.Problem(element)}).");
                return text;
            }
            if (bind.TryLocalize(text, held: false, out var data, out var fits, out var error) && fits)
                return data;
            _keptAsTyped($"XFA datasets for '{field.FullName}' hold the value as typed: " +
                  (error.Length > 0 ? error : $"it does not fit the form's picture {bind.Source}"));
            return data.Length > 0 ? data : text;
        }

        private void WriteExclGroup(FieldRef field, XfaFormNode group, string? value)
        {
            var members = group.Children.Where(c => c.Kind == XfaNodeKind.Field).ToList();
            XfaFormNode? selected = null;
            if (!IsOff(value))
            {
                selected = members.FirstOrDefault(m => XfaValues.OnValue(m) == value);
                if (selected == null)
                {
                    // The AcroForm on-state names need not equal the XFA items
                    // (a producer may number them); fall back to widget order.
                    var exports = field.ButtonExportValues;
                    int index = -1;
                    for (int i = 0; i < exports.Count; i++)
                        if (exports[i] == value) index = i;
                    var checkMembers = members.Where(m => UiKind(m.Element) == "checkButton").ToList();
                    if (index >= 0 && index < checkMembers.Count && exports.Count == checkMembers.Count)
                        selected = checkMembers[index];
                }
                if (selected == null)
                {
                    _note($"XFA datasets not updated for '{field.FullName}': value '{value}' matches no " +
                          "member of its exclusion group.");
                    return;
                }
            }

            // Long exclusion format (XFA 3.3 p196): members bound to their own
            // data values. Short format: the group's own data value.
            var boundMembers = members.Where(m => m.BoundData != null).ToList();
            if (group.BoundData == null && boundMembers.Count > 0)
            {
                foreach (var member in boundMembers)
                    SetText(field, member.BoundData!,
                        ReferenceEquals(member, selected) ? XfaValues.OnValue(member) : XfaValues.OffValue(member));
                return;
            }

            SetText(field, EnsureData(field, group), selected == null ? string.Empty : XfaValues.OnValue(selected));
        }

        private void WriteMultiSelect(FieldRef field, XElement? data, string text)
        {
            if (data == null)
                return;
            // XFA 3.3 p198: a multi-select choice list binds to a data group whose
            // children hold one value each; the field value is them joined by newlines.
            var lines = text.Split('\n').Where(l => l.Length > 0).ToList();
            if (lines.Count == 0)
            {
                WriteNull(data);
                return;
            }
            RemoveNullMarker(data);
            data.RemoveNodes();
            var ns = ChildNamespace(data);
            foreach (var line in lines)
                data.Add(new XElement(ns + "value", line));
            _changed = true;
        }

        /// <param name="htmlValue">
        /// The field holds rich text (<c>value/exData</c>). Real forms save it as an XHTML body without the
        /// XHTML namespace, which is the value all the same, not a group of values (#2631).
        /// </param>
        private void SetText(FieldRef field, XElement? data, string text, bool htmlValue = false)
        {
            if (data == null)
                return;

            bool rich = data.Elements().Any();
            if (rich)
            {
                if (XfaRichText.FindXhtmlBody(data) == null
                    && !(htmlValue && data.Elements().All(e => e.Name.LocalName is "body" or "html")))
                {
                    _note($"XFA datasets not updated for '{field.FullName}': its data node is a group, " +
                          "not a value.");
                    return;
                }
                // A rich-text value replaced by plain text: drop the XHTML and
                // the content type that announced it.
                data.Attributes().Where(a => a.Name.LocalName == "contentType"
                    && a.Name.NamespaceName.StartsWith(DataNamespacePrefix, StringComparison.Ordinal)).Remove();
            }

            if (text.Length == 0)
            {
                WriteNull(data);
                return;
            }

            bool hadNullMarker = RemoveNullMarker(data);
            if (!rich && !hadNullMarker && data.Value == text && !data.Nodes().Skip(1).Any())
                return;

            data.RemoveNodes();
            data.Add(new XText(text));
            _changed = true;
        }

        /// <summary>
        /// #2032: a cleared value is null, unloaded as its <c>nullType</c> says (XFA 3.3 p151): <c>empty</c>
        /// (the default) as an empty element with no marker, <c>xsi</c> as an empty element marked
        /// <c>xsi:nil="true"</c>, <c>exclude</c> as no element at all.
        /// </summary>
        private void WriteNull(XElement data)
        {
            var nullType = XfaNulls.Of(data);
            // Same-named nodes are read back by position, so removing one that others follow would give
            // each of them the value of the next; it stays, empty.
            if (nullType == XfaNullType.Exclude && !data.ElementsAfterSelf(data.Name).Any())
            {
                if (data.Parent != null)
                {
                    data.Remove();
                    _changed = true;
                }
                return;
            }

            bool changedBefore = _changed;
            var before = data.ToString(SaveOptions.DisableFormatting);
            RemoveNullMarker(data);
            data.RemoveNodes();
            if (nullType == XfaNullType.Xsi)
            {
                if (data.GetPrefixOfNamespace(XfaNulls.Xsi) == null)
                    data.SetAttributeValue(XNamespace.Xmlns + "xsi", XfaNulls.Xsi.NamespaceName);
                data.SetAttributeValue(XfaNulls.Xsi + "nil", "true");
            }
            _changed = changedBefore || data.ToString(SaveOptions.DisableFormatting) != before;
        }

        /// <summary>
        /// Drop an <c>xsi:nil</c> marker before a write (#2020). Every write states the node's
        /// nullness afresh: a value makes it non-null (XFA 3.3 p141: an assigned value means the
        /// node "is no longer marked as null"), and a cleared field is null. With the default
        /// nullType <c>empty</c> (p150; excise reads no data description) both unload with no
        /// marker, as <c>&lt;n&gt;value&lt;/n&gt;</c> and <c>&lt;n/&gt;</c> (p151). A kept
        /// <c>"true"</c> would load the new value as null; a kept <c>"false"</c> would load a
        /// cleared node as a non-null empty string (p139-140). Any prefix and both the 2001 URI
        /// real forms use and the 2000/10 one the spec names (p139) count.
        /// </summary>
        private bool RemoveNullMarker(XElement data)
        {
            var markers = data.Attributes().Where(a => a.Name.LocalName == "nil"
                && a.Name.NamespaceName.EndsWith("XMLSchema-instance", StringComparison.Ordinal)).ToList();
            if (markers.Count == 0)
                return false;
            foreach (var marker in markers)
                marker.Remove();
            _changed = true;
            return true;
        }

        /// <summary>The node the merge bound, without creating one.</summary>
        /// <summary>
        /// When the written field is a check box: every OTHER check box bound to the same data node,
        /// with its on-value and whether the node holds it (#2285). Empty for anything else.
        /// </summary>
        public List<(XfaFormNode Node, string OnValue, bool IsOn)> SharedCheckSiblings()
        {
            var result = new List<(XfaFormNode, string, bool)>();
            var target = Target;
            if (target.Kind != XfaNodeKind.Field || UiKind(target.Element) != "checkButton"
                || (_chain.Count > 1 && XfaFieldMap.SelectsThroughGroup(_chain[^2]))
                || FindData(target) is not { } data)
                return result;
            var pending = new Stack<XfaFormNode>();
            pending.Push(_snapshot.Form);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                foreach (var child in node.Children)
                    pending.Push(child);
                if (ReferenceEquals(node, target) || node.Kind != XfaNodeKind.Field
                    || UiKind(node.Element) != "checkButton" || !ReferenceEquals(FindData(node), data))
                    continue;
                var on = XfaValues.OnValue(node);
                result.Add((node, on, data.Value == on));
            }
            return result;
        }

        private XElement? FindData(XfaFormNode node)
        {
            // A node an exclude-null clear removed (#2032) is no longer bound.
            if (node.BoundData != null && (node.BoundData.Parent != null || ReferenceEquals(node.BoundData, _snapshot.DataRoot)))
                return node.BoundData;
            if (BindMatch(node.Element) == "global" && _snapshot.DataRoot != null
                && node.Element.Attr("name") is { Length: > 0 } name)
            {
                return XfaMerge.FindGlobal(_snapshot.DataRoot, name, budget: null);
            }
            return null;
        }

        /// <summary>
        /// The bound data node, created when the merge found none — as an XFA
        /// processor's merge creates it (XFA 3.3 p199; ch. 4 re-normalization,
        /// p209). Never for <c>match="none"</c> (no data by design). A
        /// <c>dataRef</c> creates the node its ref names (p199, #2021).
        /// </summary>
        private XElement? EnsureData(FieldRef field, XfaFormNode node)
        {
            if (FindData(node) is { } existing)
            {
                node.BoundData = existing;
                return existing;
            }

            var match = BindMatch(node.Element);
            var name = node.Element.Attr("name");
            if (match == "none")
                return null;
            if (match == "dataRef")
            {
                // p200: a dataRef binding does not use the name, so a nameless object binds too.
                var reference = node.Element.Child("bind")?.Attr("ref");
                XElement? refScope = null;
                if (RefStartsAtScope(reference))
                {
                    refScope = EnsureScope(field);
                    if (refScope == null)
                        return null;
                }
                var dataRef = CreateByDataRef(field, reference, refScope);
                if (dataRef != null)
                    node.BoundData = dataRef;
                return dataRef;
            }
            if (string.IsNullOrEmpty(name))
            {
                _note($"XFA datasets not updated for '{field.FullName}': it has no data node and its " +
                      "binding (unnamed) is not one excise creates.");
                return null;
            }

            XElement? parent;
            if (match == "global")
            {
                // Global data lives outside any record subtree, at the record
                // level or above (XFA 3.3 p245-246): the W-9 keeps c1_1 there.
                parent = _snapshot.EnsureDataRoot(_chain[0].Element.Attr("name"));
            }
            else
            {
                parent = EnsureScope(field);
            }
            if (parent == null)
                return null;

            var created = NewData(ChildNamespace(parent), name);
            if (match == "global")
                parent.Add(created);
            else
                AddInMergeOrder(ScopeOwner(_chain.Count - 1), node, parent, created);
            node.BoundData = created;
            _changed = true;
            return created;
        }

        /// <summary>
        /// The data group the target's container binds within, walking the
        /// chain and creating each missing data group a named,
        /// <c>match="once"</c> subform instance would have bound.
        /// </summary>
        public XElement? EnsureScope(FieldRef field)
        {
            var scope = _snapshot.EnsureDataRoot(_chain[0].Element.Attr("name"));
            if (scope == null)
            {
                _note($"XFA datasets not updated for '{field.FullName}': the root subform is unnamed, so " +
                      "there is no data record to create.");
                return null;
            }
            _chain[0].DataScope ??= scope;

            for (int i = 1; i < _chain.Count - 1; i++)
            {
                var container = _chain[i];
                if (container.Kind != XfaNodeKind.Subform)
                    continue;   // areas and exclusion groups bind in their parent's scope

                var name = container.Element.Attr("name");
                var match = BindMatch(container.Element);
                if (string.IsNullOrEmpty(name) || match is "none" or "global" || container.Element.Attr("scope") == "none")
                    continue;   // transparent to data (XfaMerge.ExpandSubform; scope="none", p849)

                if (container.DataScope != null)
                {
                    scope = container.DataScope;
                    continue;
                }

                if (match == "dataRef")
                {
                    var reference = container.Element.Child("bind")?.Attr("ref");
                    var bound = CreateByDataRef(field, reference, RefStartsAtScope(reference) ? scope : null);
                    if (bound == null)
                        return null;
                    container.DataScope = bound;
                    scope = bound;
                    continue;
                }

                var group = NewData(ChildNamespace(scope), name);
                AddInMergeOrder(ScopeOwner(i), container, scope, group);
                container.DataScope = group;
                scope = group;
                _changed = true;
            }
            return scope;
        }

        /// <summary>
        /// Add the data node created for <paramref name="target"/>. The merge gives same-named objects of
        /// one scope their data nodes in document order (XFA 3.3 p191), so a node created for the third of
        /// three same-named groups alone would be read back as the first one's. The namesakes before it
        /// that have no node get one first, holding the value they show, as an XFA processor's merge
        /// creates each missing one (p209), and the new node goes between its neighbours'.
        /// </summary>
        private static void AddInMergeOrder(XfaFormNode owner, XfaFormNode target, XElement parent, XElement created)
        {
            var name = created.Name.LocalName;
            var namesakes = new List<XfaFormNode>();
            CollectNamesakes(owner, name, parent, namesakes);
            int at = namesakes.FindIndex(n => ReferenceEquals(n, target));

            XElement? previous = null;
            for (int i = 0; i < at; i++)
            {
                var data = NodeIn(namesakes[i], parent);
                if (data == null)
                {
                    data = Placeholder(namesakes[i], created.Name);
                    Insert(data, previous, i + 1);
                }
                previous = data;
            }
            Insert(created, previous, at + 1);

            void Insert(XElement element, XElement? after, int next)
            {
                if (after != null)
                    after.AddAfterSelf(element);
                else if (at >= 0 && namesakes.Skip(next).Select(n => NodeIn(n, parent)).FirstOrDefault(d => d != null) is { } following)
                    following.AddBeforeSelf(element);
                else
                    parent.Add(element);
            }
        }

        /// <summary>The container whose data scope the object at <paramref name="index"/> of the chain binds in.</summary>
        private XfaFormNode ScopeOwner(int index)
        {
            for (int i = index - 1; i > 0; i--)
            {
                if (_chain[i].Kind == XfaNodeKind.Subform && !IsTransparent(_chain[i].Element))
                    return _chain[i];
            }
            return _chain[0];
        }

        /// <summary>A subform that binds no data group: its children bind in the enclosing scope.</summary>
        private static bool IsTransparent(XElement subform)
            => string.IsNullOrEmpty(subform.Attr("name")) || BindMatch(subform) is "none" or "global" || subform.Attr("scope") == "none";

        /// <summary>The objects that bind by <paramref name="name"/> in one scope, in the order the merge reaches them.</summary>
        private static void CollectNamesakes(XfaFormNode container, string name, XElement scope, List<XfaFormNode> into)
        {
            foreach (var child in container.Children)
            {
                bool binds = child.Kind is XfaNodeKind.Field or XfaNodeKind.ExclGroup or XfaNodeKind.Subform
                             && BindMatch(child.Element) == "once";
                bool transparent = child.Kind == XfaNodeKind.Area
                                   || (child.Kind == XfaNodeKind.Subform && IsTransparent(child.Element));
                if (binds && !transparent && child.Element.Attr("name") == name)
                    into.Add(child);
                // The members of an exclusion group with no data node of its own bind in the group's scope (p196).
                if (transparent || (child.Kind == XfaNodeKind.ExclGroup && NodeIn(child, scope) == null))
                    CollectNamesakes(child, name, scope, into);
            }
        }

        /// <summary>The data node the merge bound <paramref name="node"/> to among the children of <paramref name="scope"/>.</summary>
        private static XElement? NodeIn(XfaFormNode node, XElement scope)
            => node.BoundData != null && ReferenceEquals(node.BoundData.Parent, scope) ? node.BoundData
                : node.Kind != XfaNodeKind.Field && node.DataScope != null && ReferenceEquals(node.DataScope.Parent, scope) ? node.DataScope
                : null;

        /// <summary>A data node for an object that has none: an empty group, or the value the object shows (its template default).</summary>
        private static XElement Placeholder(XfaFormNode node, XName name)
        {
            var element = new XElement(name);
            if (node.Kind == XfaNodeKind.Subform)
            {
                element.SetAttributeValue(XName.Get("dataNode", DefaultDataNamespace), "dataGroup");
                node.DataScope = element;
                return element;
            }

            node.BoundData = element;
            var shown = node.Kind == XfaNodeKind.ExclGroup
                ? node.Children.Where(c => c.Kind == XfaNodeKind.Field && XfaValues.IsOn(c)).Select(XfaValues.OnValue).FirstOrDefault()
                : node.Value;
            if (node.RichValue != null)
                element.Add(new XElement(node.RichValue));
            else if (!string.IsNullOrEmpty(shown))
                element.Add(new XText(XfaBindPicture.TryCreate(node.Element) is { } bind && bind.TryLocalize(shown, held: true, out var local, out _, out _) ? local : shown));
            return element;
        }

        /// <summary>
        /// The node a <c>dataRef</c> names, created with any missing ancestor when absent (XFA 3.3
        /// p199, #2021) through <see cref="XfaSom.EvaluateOrCreate"/>; null (and a note) when the
        /// expression is one the spec or excise refuses to create.
        /// </summary>
        private XElement? CreateByDataRef(FieldRef field, string? reference, XElement? scope)
        {
            var root = _snapshot.EnsureDataRoot(_chain[0].Element.Attr("name"));
            if (root == null)
            {
                _note($"XFA datasets not updated for '{field.FullName}': the root subform is unnamed, so " +
                      "there is no data record to create.");
                return null;
            }

            var node = XfaSom.EvaluateOrCreate(reference, scope, root, new XfaBudget(MergeTimeLimit, CancellationToken.None),
                (parent, name) =>
                {
                    var child = NewData(ChildNamespace(parent), name);
                    parent.Add(child);
                    return child;
                },
                out var created, out var refusal);
            if (node == null)
            {
                _note($"XFA datasets not updated for '{field.FullName}': it has no data node and {refusal}.");
                return null;
            }
            if (created)
                _changed = true;
            return node;
        }

        /// <summary>A <c>$</c> or bare relative ref starts at the binding object's data scope.</summary>
        private static bool RefStartsAtScope(string? reference)
        {
            var expr = (reference ?? string.Empty).Trim();
            return !(expr.StartsWith("$record", StringComparison.Ordinal)
                     || expr.StartsWith("$data", StringComparison.Ordinal)
                     || expr.StartsWith('!')
                     || expr.StartsWith("xfa.", StringComparison.Ordinal));
        }

        /// <summary>
        /// A new data node for a template name. The template need not hold a legal XML name; a value
        /// that cannot be stored is refused, as any other the caller reports.
        /// </summary>
        internal static XElement NewData(XNamespace ns, string name)
        {
            try
            {
                return new XElement(ns + name);
            }
            catch (XmlException)
            {
                throw new XfaLayoutException("the template names a field or its container in a way XML data cannot hold.");
            }
        }

        internal static XNamespace ChildNamespace(XElement parent)
            => parent.Name.NamespaceName.StartsWith(DataNamespacePrefix, StringComparison.Ordinal)
                ? XNamespace.None
                : parent.Name.Namespace;
    }

    private static bool IsOff(string? value) => value == null || value == "Off";

    private static string NormalizeNewlines(string value)
        => value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static string BindMatch(XElement element) => element.Child("bind").AttrOr("match", "once");

    private static string? UiKind(XElement field)
        => field.Child("ui")?.Elements()
            .FirstOrDefault(w => w.Name.LocalName is not ("extras" or "picture"))?.Name.LocalName;

    /// <summary>
    /// A choice list with a display column and a <c>save="1"</c> column stores
    /// the saved value of the chosen row (XFA 3.3 p758, p760). The AcroForm
    /// value may be either; a display text maps to its row's saved value. The
    /// rows are this instance's (<see cref="XfaValues.ChoiceItems"/>: resolved
    /// <c>bindItems</c> and <c>items ref</c> included).
    /// </summary>
    private static string SaveValueFor(XfaFormNode field, string value)
    {
        var items = XfaValues.ChoiceItems(field);
        if (items.Any(i => i.Save == value))
            return value;
        foreach (var item in items)
        {
            if (item.Display == value)
                return item.Save;
        }
        return value;
    }

    // ---------------------------------------------------------------- packets

    private enum Carrier
    {
        /// <summary>The datasets packet is its own well-formed stream in the /XFA array.</summary>
        PacketStream,
        /// <summary>/XFA is one stream holding the whole XDP.</summary>
        SingleStream,
        /// <summary>The /XFA array has no datasets packet; one is inserted on first write.</summary>
        MissingPacket,
        /// <summary>The datasets packet is not well-formed alone; the array is rewritten as one stream.</summary>
        Collapsed,
    }

    /// <summary>The parsed datasets and merged form of one /XFA value.</summary>
    private sealed class Snapshot
    {
        private PdfObject _xfa;
        private Carrier _carrier;
        private PdfStream? _stream;
        private byte[]? _streamBytes;
        private readonly XDocument _document;
        private readonly Encoding _encoding;
        private readonly XNamespace _dataNamespace;
        private bool _formPacketChecked;

        private Snapshot(PdfObject xfa, Carrier carrier, PdfStream? stream, XDocument document,
            Encoding encoding, XfaFormNode form, XElement? dataRoot, XNamespace dataNamespace)
        {
            _xfa = xfa;
            _carrier = carrier;
            _stream = stream;
            _streamBytes = stream?.DecodedData;
            _document = document;
            _encoding = encoding;
            Form = form;
            DataRoot = dataRoot;
            _dataNamespace = dataNamespace;
        }

        public XfaFormNode Form { get; }

        public XElement? DataRoot { get; private set; }

        /// <summary>
        /// Still the bytes this snapshot parsed: the same /XFA object, and the
        /// datasets stream holds the very array this snapshot wrote or read.
        /// Anything else (a scrub, a redaction, a rewrite) forces a re-parse.
        /// </summary>
        public bool IsCurrent(PdfDocument document)
        {
            if (!XfaXmlCarrier.TryGetXfa(document, out _, out var entry)
                || !ReferenceEquals(document.Resolve(entry), _xfa))
            {
                return false;
            }
            return _carrier switch
            {
                Carrier.MissingPacket => _xfa is PdfArray array && FindPacket(document, array, "datasets") == null,
                _ => _stream != null && ReferenceEquals(_stream.DecodedData, _streamBytes),
            };
        }

        public static Snapshot? TryBuild(PdfDocument document, PdfObject xfa, out string reason)
        {
            reason = string.Empty;
            if (!XfaPackets.TryRead(document, out var packets, out reason) || packets == null)
                return null;

            Carrier carrier;
            PdfStream? stream;
            XDocument? xml;
            Encoding encoding;

            if (xfa is PdfStream single)
            {
                carrier = Carrier.SingleStream;
                stream = single;
                if (!XfaXmlCarrier.TryLoadXml(single.DecodedData, out xml, out encoding))
                {
                    reason = "the XFA stream is not well-formed XML.";
                    return null;
                }
            }
            else if (xfa is PdfArray array)
            {
                stream = FindPacket(document, array, "datasets");
                if (stream == null)
                {
                    carrier = Carrier.MissingPacket;
                    encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                    xml = new XDocument();
                }
                else if (XfaXmlCarrier.TryLoadXml(stream.DecodedData, out xml, out encoding))
                {
                    carrier = Carrier.PacketStream;
                }
                else
                {
                    carrier = Carrier.Collapsed;
                    var streams = XfaXmlCarrier.ResolvePacketStreams(document, array);
                    if (!XfaXmlCarrier.TryLoadXml(XfaXmlCarrier.Concatenate(streams), out xml, out encoding))
                    {
                        reason = "the XFA datasets packet is not well-formed XML.";
                        return null;
                    }
                }
            }
            else
            {
                reason = "the /XFA entry is neither a stream nor a packet array.";
                return null;
            }

            var datasets = FindDatasets(xml);
            var data = datasets?.Elements().FirstOrDefault(e =>
                e.Name.LocalName == "data" && e.Name.Namespace == datasets.Name.Namespace);
            var dataRoot = data?.Elements().FirstOrDefault();
            XNamespace dataNamespace = datasets?.Name.Namespace ?? (XNamespace)DefaultDataNamespace;

            try
            {
                var budget = new XfaBudget(MergeTimeLimit, CancellationToken.None);
                var report = new XfaReport();
                var template = new XfaTemplate(packets.Template, budget, report, packets.LocaleSet);
                var form = new XfaMerge(budget, report, dataRoot).Merge(template.Root);
                return new Snapshot(xfa, carrier, stream, xml, encoding, form, dataRoot, dataNamespace);
            }
            catch (XfaLayoutException ex)
            {
                reason = ex.Message;
                return null;
            }
        }

        /// <summary>The record data group, created (with datasets and data) when absent.</summary>
        public XElement? EnsureDataRoot(string? rootName)
        {
            if (DataRoot != null)
                return DataRoot;
            if (string.IsNullOrEmpty(rootName))
                return null;

            var datasets = FindDatasets(_document);
            if (datasets == null)
            {
                datasets = new XElement(_dataNamespace + "datasets",
                    new XAttribute(XNamespace.Xmlns + "xfa", _dataNamespace.NamespaceName));
                if (_document.Root == null)
                    _document.Add(datasets);
                else
                    InsertAfterTemplate(_document.Root, datasets);
            }

            var data = datasets.Elements(datasets.Name.Namespace + "data").FirstOrDefault();
            if (data == null)
            {
                data = new XElement(datasets.Name.Namespace + "data");
                datasets.Add(data);
            }

            DataRoot = Writer.NewData(XNamespace.None, rootName);
            data.Add(DataRoot);
            return DataRoot;
        }

        /// <summary>Serialize and replace the carrier stream; reset a non-empty form packet.</summary>
        public void Store(PdfDocument document, Action<string> note)
        {
            if (!XfaXmlCarrier.TryGetXfa(document, out var acroForm, out _))
                return;

            if (!_formPacketChecked)
            {
                _formPacketChecked = true;
                // A packet array keeps the form packet in its own stream; a
                // single or collapsed XDP carries it inside _document.
                if (_carrier is Carrier.PacketStream or Carrier.MissingPacket)
                    ResetFormPacketStream(document, (PdfArray)_xfa, note);
                else
                    ResetFormPacketElement(_document, note);
            }

            var bytes = Serialize(_document, _encoding);
            switch (_carrier)
            {
                case Carrier.PacketStream:
                case Carrier.SingleStream:
                    _stream!.DecodedData = bytes;
                    break;

                case Carrier.MissingPacket:
                    {
                        var array = (PdfArray)_xfa;
                        _stream = PdfStream.CreateCompressed(bytes);
                        var reference = document.AddIndirectObject(_stream);
                        InsertPacket(document, array, "datasets", reference);
                        _carrier = Carrier.PacketStream;
                        break;
                    }

                case Carrier.Collapsed:
                    _stream = PdfStream.CreateCompressed(bytes);
                    acroForm["XFA"] = document.AddIndirectObject(_stream);
                    _xfa = _stream;
                    _carrier = Carrier.SingleStream;
                    break;
            }
            _streamBytes = _stream!.DecodedData;
        }

        private static XElement? FindDatasets(XDocument xml)
        {
            if (xml.Root is not { } root)
                return null;
            IEnumerable<XElement> candidates = root.Name.LocalName == "xdp" ? root.Elements() : new[] { root };
            return candidates.FirstOrDefault(e => e.Name.LocalName == "datasets"
                && e.Name.NamespaceName.StartsWith(DataNamespacePrefix, StringComparison.Ordinal));
        }

        private static void InsertAfterTemplate(XElement xdpRoot, XElement datasets)
        {
            var template = xdpRoot.Elements().FirstOrDefault(e => e.Name.LocalName == "template");
            if (template != null)
                template.AddAfterSelf(datasets);
            else
                xdpRoot.Add(datasets);
        }

        private static void InsertPacket(PdfDocument document, PdfArray array, string name, PdfReference stream)
        {
            // After the template packet, as Designer orders them; else before the postamble.
            int at = -1;
            for (int i = 0; i + 1 < array.Count; i += 2)
            {
                var packetName = (document.Resolve(array[i]) as PdfString)?.Value;
                if (packetName == "template")
                    at = i + 2;
                else if (packetName == "postamble" && at < 0)
                    at = i;
            }
            if (at < 0)
                at = array.Count;
            array.Insert(at, stream);
            array.Insert(at, new PdfString(name));
        }
    }

    internal static PdfStream? FindPacket(PdfDocument document, PdfArray array, string name)
    {
        for (int i = 0; i + 1 < array.Count; i += 2)
        {
            if ((document.Resolve(array[i]) as PdfString)?.Value == name
                && document.Resolve(array[i + 1]) is PdfStream stream)
            {
                return stream;
            }
        }
        return null;
    }

    /// <summary>
    /// Owner decision 8 on #1547: the <c>form</c> packet is an application's
    /// saved Form DOM, which Adobe products overlay on the form AFTER merging
    /// the data (XFA 3.3 p81-82, p1263; the spec defines neither its syntax nor
    /// a checksum). Once the datasets change, a non-empty one could override
    /// the new values on reopen and keeps old state in the file, so it is
    /// reset to an empty element of the same namespace — the shape the IRS
    /// forms ship with. An already-empty packet is left byte-identical.
    /// </summary>
    private const string FormPacketResetNote =
        "XFA form packet (saved form state) reset to empty so the new datasets values apply on reopen.";

    private static void ResetFormPacketStream(PdfDocument document, PdfArray array, Action<string> note)
    {
        var stream = FindPacket(document, array, "form");
        if (stream == null)
            return;
        if (!XfaXmlCarrier.TryLoadXml(stream.DecodedData, out var packet, out var encoding)
            || packet.Root is not { } root)
        {
            note("XFA form packet is not well-formed XML and was left as it is.");
            return;
        }
        if (IsEmptyFormPacket(root))
            return;
        stream.DecodedData = Serialize(new XDocument(new XElement(root.Name)), encoding);
        note(FormPacketResetNote);
    }

    private static void ResetFormPacketElement(XDocument whole, Action<string> note)
    {
        if (whole.Root is not { } xdp || xdp.Name.LocalName != "xdp")
            return;
        var form = xdp.Elements().FirstOrDefault(e => e.Name.LocalName == "form"
            && e.Name.NamespaceName.StartsWith(FormNamespacePrefix, StringComparison.Ordinal));
        if (form == null || IsEmptyFormPacket(form))
            return;
        form.ReplaceWith(new XElement(form.Name));
        note(FormPacketResetNote);
    }

    private static bool IsEmptyFormPacket(XElement form)
        => !form.Attributes().Any(a => !a.IsNamespaceDeclaration)
           && !form.Nodes().Any(n => n is not XText text || !string.IsNullOrWhiteSpace(text.Value));

    /// <summary>
    /// Serialize as <c>XfaXmlCarrier</c> does (declaration kept or omitted as
    /// read, no indentation, detected encoding), with CR in text entitized so
    /// nothing is lost to XML line-end normalization on the next read.
    /// </summary>
    private static byte[] Serialize(XDocument document, Encoding encoding)
    {
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings
        {
            Encoding = encoding,
            OmitXmlDeclaration = document.Declaration == null,
            Indent = false,
            NewLineHandling = NewLineHandling.Entitize,
            CloseOutput = false,
        }))
        {
            document.Save(writer);
        }
        return output.ToArray();
    }
}
