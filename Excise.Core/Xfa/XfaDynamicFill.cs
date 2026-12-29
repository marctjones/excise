using System.Globalization;
using System.Xml;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Xfa;

/// <summary>
/// What a dynamic XFA form laid out in this session needs for filling (#2029): the layout options (so a
/// re-layout runs as the first one did), the merged form and its field map. Kept on
/// <see cref="PdfDocument.XfaFillSession"/> and replaced by every re-layout.
/// </summary>
internal sealed class XfaFillSession
{
    private readonly List<string> _notes = new();
    private readonly List<string> _newScriptProblems = new();
    private readonly List<string> _newMessages = new();
    private readonly HashSet<string> _toldEventProblems = new(StringComparer.Ordinal);

    public XfaFillSession(XfaLayoutOptions options, XfaFormNode form, IReadOnlyList<XfaFieldInfo> fields)
    {
        Options = options;
        Form = form;
        Fields = fields;
    }

    public XfaLayoutOptions Options { get; }

    /// <summary>The one limit for all scripts of the current entry, or of the opening.</summary>
    public XfaScriptClock Scripts { get; set; } = new(CancellationToken.None);

    /// <summary>Set while the form is worked on beside the document (<see cref="XfaFormWork"/>); null on a document's own session.</summary>
    public XfaFormCopy? Copy { get; init; }

    /// <summary>The merged form of the latest layout (SOM paths resolve against it).</summary>
    public XfaFormNode Form { get; private set; }

    /// <summary>The field map of the latest layout.</summary>
    public IReadOnlyList<XfaFieldInfo> Fields { get; private set; }

    /// <summary>What filling reported (a reset form packet, layout omissions), one line each.</summary>
    public IReadOnlyList<string> Notes => _notes;

    /// <summary>
    /// #2690: the presence event scripts gave parts of the form, by SOM path, and what else they changed that
    /// the data has no place for (<see cref="XfaScriptState"/>). Every layout starts from the
    /// template, so this is applied again each time; a snapshot for Undo holds it with the data.
    /// </summary>
    public IReadOnlyDictionary<string, string> Presence { get; set; } = new Dictionary<string, string>();

    /// <summary>#2878: the form's own JavaScript functions and variables, as the latest scripts left them.</summary>
    public XfaLibraries Libraries { get; set; } = new();

    /// <summary>#2689: why a calculated value of the latest layout may be wrong; empty when all formulas ran.</summary>
    public IReadOnlyList<string> CalculationProblems { get; set; } = [];

    /// <summary>What the last fill changed beside its own field; null when no script changed anything.</summary>
    public XfaFillChange? LastChange { get; set; }

    /// <summary>The message of each <c>validate</c> script that did not accept the last fill (#2690).</summary>
    public IReadOnlyList<string> LastCheckProblems { get; set; } = [];

    /// <summary>A button was pressed, not a field filled: each press says what went wrong, also when the one before said it.</summary>
    public bool Pressed { get; set; }

    /// <summary>The button pressed changed nothing about the form, so it was not laid out again.</summary>
    public bool Unchanged { get; set; }

    /// <summary>A session for working on a copy of the form, which reports back through <see cref="Adopt"/>.</summary>
    public XfaFillSession ForCopy(XfaFormCopy copy, XfaScriptClock scripts) => new(Options, Form, Fields)
    {
        Copy = copy,
        Scripts = scripts,
        Presence = Presence,
        Libraries = Libraries.Copy(),
        CalculationProblems = CalculationProblems,
    };

    /// <summary>Take over what working on a copy changed and reported; the pages have been written.</summary>
    public void Adopt(XfaFillSession worked)
    {
        Presence = worked.Presence;
        Libraries = worked.Libraries;
        LastCheckProblems = worked.LastCheckProblems;
        foreach (var problem in worked._toldEventProblems)
            EventFailed(problem, again: worked.Pressed);
        foreach (var note in worked.Notes)
            Note(note);
        TellMessages(worked._newMessages);
        TakeCalculationProblems(worked.CalculationProblems);
    }

    public void Update(XfaFormNode form, IReadOnlyList<XfaFieldInfo> fields)
    {
        Form = form;
        Fields = fields;
    }

    public void Note(string line)
    {
        if (!_notes.Contains(line))
            _notes.Add(line);
    }

    /// <summary>Keep the latest layout's problems; one the layout before did not have is news.</summary>
    public void TakeCalculationProblems(IReadOnlyList<string> problems)
    {
        // Not a note: the next fill may put it right, so whoever wants the state reads CalculationProblems.
        _newScriptProblems.AddRange(problems.Except(CalculationProblems));
        CalculationProblems = problems;
    }

    /// <summary>A script a fill set off did not finish. Said once, but for <paramref name="again"/>: the same field may be filled many times.</summary>
    public void EventFailed(string problem, bool again = false)
    {
        if (!_toldEventProblems.Add(problem) && !again)
            return;
        _newScriptProblems.Add(problem);
        Note($"XFA: a script of the form did not finish: {problem}");
    }

    /// <summary>Messages scripts show (#2754), as the form words them.</summary>
    public void TellMessages(IEnumerable<string> messages)
    {
        foreach (var message in messages)
        {
            if (_newMessages.Count < XfaReport.MaxMessages && !_newMessages.Contains(message))
                _newMessages.Add(message);
        }
    }

    /// <summary>The form's messages since the last call, for the person filling it. Document text: escape it for display.</summary>
    public IReadOnlyList<string> TakeNewMessages()
    {
        var messages = _newMessages.ToList();
        _newMessages.Clear();
        return messages;
    }

    /// <summary>
    /// A person or an event script gave <paramref name="info"/> a value. When a script of the form's opening
    /// sets it too, remember whose value stands (<see cref="XfaScriptState.Filled"/>).
    /// </summary>
    public void KeepValue(XfaFieldInfo info)
    {
        var path = info.GroupSomPath ?? info.SomPath;
        if (info.Node.ValueSetOnOpen || info.Node.Children.Exists(m => m.ValueSetOnOpen)
            || (info.GroupSomPath != null && Fields.Any(f => f.GroupSomPath == path && f.Node.ValueSetOnOpen)))
            Presence = new Dictionary<string, string>(Presence, StringComparer.Ordinal) { [XfaScriptState.Filled(path)] = "1" };
    }

    /// <summary>The script problems since the last call, for a message to the person filling the form.</summary>
    public IReadOnlyList<string> TakeNewScriptProblems()
    {
        var problems = _newScriptProblems.ToList();
        _newScriptProblems.Clear();
        return problems;
    }

    /// <summary>The body field or exclusion group whose SOM path is <paramref name="somPath"/>; null otherwise.</summary>
    public XfaFieldInfo? Find(string somPath)
        => Fields.FirstOrDefault(f => !f.InPageArea && f.SomPath == somPath);
}

/// <summary>#2690: the form data before and after a fill whose scripts changed more than the field filled, for Undo and Redo.</summary>
internal sealed record XfaFillChange(XfaDataSnapshot Before, XfaDataSnapshot After);

/// <summary>
/// #2030: what the form overlay shows about a field excise generated for a dynamic XFA form. A
/// non-empty <see cref="ReadOnlyReasons"/> means the field takes no value; <see cref="Hints"/> are the
/// form's declarative validation tests, shown and never enforced. Both hold document text (designer
/// messages): escape for display.
/// </summary>
/// <param name="InputRect">
/// #2275: where the field's input goes, in content-stream points: the widget box the form draws, without
/// its caption. The generated widget's <c>/Rect</c> is the whole field (its appearance redraws the
/// caption too), so an input sized from it covered the caption and, on a row-wide field, the row.
/// Null when the layout drew no widget box; the caller falls back to the field's rectangle.
/// </param>
/// <param name="Label"><see cref="XfaFieldInfo.Label"/>.</param>
internal sealed record XfaFieldEditInfo(IReadOnlyList<string> ReadOnlyReasons, IReadOnlyList<string> Hints, PdfRectangle? InputRect = null, string? Label = null)
{
    public bool Editable => ReadOnlyReasons.Count == 0;
}

/// <summary>
/// #2029 (XFA Phase 3 S2): set a value of a dynamic XFA form excise laid out, the way an XFA processor
/// does. <see cref="PdfField.SetValue(string?)"/> on a generated field comes here and never changes
/// <c>/V</c> itself. In order:
/// <list type="number">
/// <item>the value is checked against the field (access, calculation, binding, bind picture, XML
/// signature, items, maximum length) and mapped to the data text: a choice's save value, a check
/// button's on or off value, an exclusion group's member on value, a bind picture's local format;</item>
/// <item>the data node is written by the static write-back's writer (<see cref="XfaStaticDataSync"/>),
/// created along the normal or <c>dataRef</c> path when absent (XFA 3.3 p199); a non-empty
/// <c>form</c> packet is reset and reported (decision 14);</item>
/// <item>the form is merged again and laid out again in place (<see cref="PdfXfaLayout.Relayout"/>),
/// which regenerates every field's <c>/V</c> and appearance from the data (K.2 consistency by
/// construction) and runs the scripts of its opening.</item>
/// <item>between the last two, the field's own event scripts run (#2690, <see cref="XfaEventScripts"/>)
/// and what they write is stored the same way. A script that fails, or writes what the form cannot store, is
/// undone alone: the person's value is kept.</item>
/// </list>
/// A refusal or a failure at any step leaves the datasets, pages and fields as they were.
/// </summary>
internal static class XfaDynamicFill
{
    /// <summary>
    /// Throw what <see cref="PdfField.SetValue(string?)"/> would for a value the field does not take, for a caller
    /// that fills it later. Changes nothing.
    /// </summary>
    internal static void Check(XfaFillSession session, string fieldName, string? value)
    {
        if (session.Find(fieldName) is not { } info)
            throw new InvalidOperationException($"Field '{fieldName}' is no longer in the form.");
        DataFor(session, info, value, fieldName, held: false, []);
    }

    /// <summary>
    /// Handle <paramref name="field"/> when it is a field excise generated for a dynamic XFA form; false
    /// for any other field (the caller then sets <c>/V</c> as usual). Throws as
    /// <see cref="PdfField.SetValue(string?)"/> documents. <paramref name="held"/>: the value is one the field
    /// held, in canonical form (<see cref="XfaTypedValue.TryRead"/>).
    /// </summary>
    public static bool TrySetValue(PdfDocument document, PdfField field, string? value, bool held = false)
    {
        // Zero cost for other documents: one /AcroForm /XFA lookup.
        if (!PdfXfaLayout.HasXfaEntry(document))
            return false;

        var session = document.XfaFillSession;
        if (session != null)
            session.Scripts = new XfaScriptClock(CancellationToken.None);
        var info = session?.Find(field.FullName);
        if (!IsGenerated(document, field))
        {
            if (info == null)
                return false;
            // A field object read before the last fill: the re-layout replaced it, and setting it would
            // change nothing the document holds.
            throw new InvalidOperationException(
                $"Field '{field.FullName}' was replaced when the XFA form was laid out again after a fill; read the " +
                "form's fields again (PdfDocument.GetAcroForm) and set the new one.");
        }
        if (session == null || info == null)
        {
            throw new InvalidOperationException(
                $"Field '{field.FullName}' was generated by excise from the XFA form when the form was laid out " +
                $"in an earlier session, and the form cannot be filled again: {document.XfaFillRefusal ?? "it was not laid out on open"}.");
        }

        Fill(document, session, info, value, field.FullName, held);
        return true;
    }

    /// <summary>The fill itself, on the document or on a copy of its form (<see cref="XfaFormWork"/>).</summary>
    internal static void Fill(PdfDocument document, XfaFillSession session, XfaFieldInfo info, string? value, string name,
        bool held, CancellationToken cancellationToken = default)
    {
        var before = CaptureData(document);
        var notes = new List<string>();
        session.LastChange = null;
        session.LastCheckProblems = [];
        string? data;
        try
        {
            data = WriteData(document, session, info, value, name, held, notes);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            before.PutBack(document);
            throw;
        }

        // Undo puts back a value the field held; what its scripts did then is put back with it, not done again.
        var runScripts = !held && session.Options.RunFormCalc;
        var entered = CaptureData(document);
        bool scripted = false;
        XfaFieldInfo? filled = info;
        var messages = new List<string>();
        IReadOnlyList<string> layoutNotes;
        try
        {
            var scriptNotes = new List<string>();
            scripted = runScripts && RunEventScripts(document, session, ref filled, value, ref data, scriptNotes, messages, cancellationToken);
            layoutNotes = LayOutFilled(document, session, entered, ref scripted, cancellationToken);
            if (scripted)
                notes.AddRange(scriptNotes);
        }
        catch (InvalidOperationException ex)
        {
            before.PutBack(document);
            throw new InvalidOperationException($"Field '{name}' of the XFA form was not filled: {ex.Message}", ex);
        }

        session.TellMessages(messages);
        foreach (var note in notes.Concat(layoutNotes))
            session.Note(note);
        if (scripted)
            session.LastChange = new XfaFillChange(before, CaptureData(document));
        if (runScripts && (scripted ? filled : info) is { } there)
            session.LastCheckProblems = RunChecks(session, there, data, cancellationToken);
    }

    /// <summary>
    /// Run the <c>click</c> scripts of <paramref name="button"/> on a copy of the form (#2878), as an entry's scripts
    /// run: each is a transaction, all of them share one time limit, and one Undo takes everything back.
    /// </summary>
    internal static void Press(PdfDocument document, XfaFillSession session, XfaFieldInfo button, CancellationToken cancellationToken)
    {
        if (button.WhyNoPress is { } reason)
            throw new InvalidOperationException($"The button '{button.SomPath}' was not pressed: {reason}.");
        var before = CaptureData(document);
        session.Pressed = true;
        session.LastChange = null;
        session.LastCheckProblems = [];
        var notes = new List<string>();
        var messages = new List<string>();
        string? data = null;
        XfaFieldInfo? pressed = button;
        var changed = RunEventScripts(document, session, ref pressed, null, ref data, notes, messages, cancellationToken);
        if (changed)
        {
            try
            {
                foreach (var note in PdfXfaLayout.Relayout(document, session, cancellationToken, eventScripts: true).Concat(notes))
                    session.Note(note);
            }
            catch (InvalidOperationException ex)
            {
                before.PutBack(document);
                session.EventFailed($"what the button changed was undone: {ex.Message}");
                changed = false;
            }
        }
        else if (session.Scripts.Ended is { } ended)
        {
            session.EventFailed(ended);
        }
        session.TellMessages(messages);
        session.Unchanged = !changed;
        if (changed)
            session.LastChange = new XfaFillChange(before, CaptureData(document));
    }

    /// <summary>
    /// Lay the form out after a fill. When it cannot be with what the scripts changed (a page more, where a
    /// page holds the user's annotation), their changes are dropped and the person's value alone is laid out.
    /// </summary>
    private static IReadOnlyList<string> LayOutFilled(PdfDocument document, XfaFillSession session, XfaDataSnapshot entered, ref bool scripted,
        CancellationToken cancellationToken)
    {
        if (scripted)
        {
            try
            {
                return PdfXfaLayout.Relayout(document, session, cancellationToken, eventScripts: true);
            }
            catch (InvalidOperationException ex)
            {
                entered.PutBack(document);
                scripted = false;
                if (ex is not XfaScriptsEndedException)
                    session.EventFailed($"what the form's scripts changed was undone: {ex.Message}");
            }
        }
        return PdfXfaLayout.Relayout(document, session, cancellationToken);
    }

    /// <summary>
    /// #2690: run the scripts the fill of <paramref name="info"/> sets off and store what each writes. Each is
    /// a transaction, its storing included. The next one runs on the form as the last one left it, calculated
    /// again. Returns whether any changed the form. A script may let only part of <paramref name="value"/>, the text
    /// typed, through; <paramref name="data"/> is then what the field holds instead. When scripts add or remove rows
    /// (#2920), <paramref name="filled"/> becomes the field where it is now, or null when its own row is gone.
    /// </summary>
    private static bool RunEventScripts(PdfDocument document, XfaFillSession session, ref XfaFieldInfo? filled, string? value, ref string? data, List<string> notes, List<string> messages,
        CancellationToken cancellationToken)
    {
        var info = filled!;
        var scripts = XfaEventScripts.After(session, info, data);
        if (scripts.Count == 0)
            return false;

        var limit = session.Options.TimeLimit < XfaEventScripts.TimeLimit ? session.Options.TimeLimit : XfaEventScripts.TimeLimit;
        var budget = new XfaBudget(limit, cancellationToken, session.Scripts);
        bool changed = false;
        (XfaFormNode Form, Func<System.Xml.Linq.XElement, XfaFormNode> NewRow, System.Xml.Linq.XElement? Data)? merged = null;
        var moves = new List<IReadOnlyDictionary<string, string?>>();
        var typed = info.UiKind is "textEdit" or "numericEdit" or "dateTimeEdit" or "passwordEdit"
            ? (value ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') : null;
        foreach (var planned in scripts)
        {
            if (Now(planned.Path) is not { } path)
                break;   // a script removed the row it is in
            var script = planned with { Path = path };
            // Out of time or stopped: LayOutFilled drops what the scripts before this one changed.
            if (!session.Scripts.MayRun())
                break;
            var before = CaptureData(document);
            var fields = session.Fields;
            try
            {
                merged ??= PdfXfaLayout.MergeForEvents(document, session, budget);
                var run = XfaScripts.RunEvent(merged.Value.Form, session.Libraries, script, data, info.Value, budget, typed,
                    pages: changed || info.UiKind != "button" ? null : document.PageCount, newRow: merged.Value.NewRow, data: merged.Value.Data);
                if (run.Failure != null)
                    session.EventFailed(run.Failure);
                if (!run.ChangedAnything)
                {
                    messages.AddRange(run.Messages);
                    foreach (var note in run.Notes)
                        session.Note($"XFA: {note}");
                    continue;
                }
                if (run.Rows.Count > 0)
                    session.Update(session.Form, XfaFieldMap.Build(merged.Value.Form, [], [], xmlSignature: false, budget));
                merged = null;
                var scriptNotes = new List<string>();
                var problem = TakeLeft(session, info, ref run, out var left, scriptNotes) ?? Store(document, session, run, scriptNotes);
                if (problem != null)
                {
                    before.PutBack(document);
                    session.Update(session.Form, fields);
                    session.EventFailed($"{script.Activity} on '{LastName(script.Path)}': {problem}");
                    continue;
                }
                messages.AddRange(run.Messages);
                if (run.Left != null)
                {
                    messages.Add(LeftMessage(info, typed!, run.Left));
                    (typed, data) = (run.Left, left);
                }
                notes.AddRange(scriptNotes);
                notes.AddRange(run.Notes.Select(n => $"XFA: {n}"));
                changed = true;
                if (run.Moved.Count > 0)
                {
                    moves.Add(run.Moved);
                    filled = Now(planned.Path) == null ? null
                        : info = info with { SomPath = After(run.Moved, info.SomPath)!, GroupSomPath = After(run.Moved, info.GroupSomPath) };
                }
            }
            catch (XfaLayoutException ex)
            {
                before.PutBack(document);
                session.Update(session.Form, fields);
                session.EventFailed($"{script.Activity} on '{LastName(script.Path)}': {ex.Message}");
                break;
            }
        }
        return changed;

        string? Now(string path) => moves.Aggregate((string?)path, (at, moved) => After(moved, at));

        static string? After(IReadOnlyDictionary<string, string?> moved, string? path) =>
            path != null && moved.TryGetValue(path, out var place) ? place : path;
    }

    /// <summary>
    /// Make what a script let through of the text typed the field's value, in place of the entry. Returns why the
    /// field can't take it, or null.
    /// </summary>
    private static string? TakeLeft(XfaFillSession session, XfaFieldInfo info, ref XfaEventRun run, out string? data, List<string> notes)
    {
        data = null;
        if (run.Left == null)
            return null;
        try
        {
            data = DataFor(session, info, run.Left, info.SomPath, held: false, notes);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return $"it leaves \"{Short(run.Left)}\" of what was typed, which the field does not take. {ex.Message}";
        }
        run = run with { Values = [.. run.Values.Where(v => v.Path != info.SomPath), new XfaValueChange(info.SomPath, info.Value, data)] };
        return null;
    }

    private static string LeftMessage(XfaFieldInfo info, string typed, string left)
    {
        var field = info.Label ?? info.Node.Element.AttrOr("name", info.SomPath);
        return info.UiKind == "passwordEdit" ? $"The form does not accept all you typed in '{Short(field)}'."
            : left.Length == 0 ? $"The form does not accept \"{Short(typed)}\" in '{Short(field)}'."
            : $"The form changed \"{Short(typed)}\" in '{Short(field)}' to \"{Short(left)}\".";
    }

    private static string LastName(string path) => path[(path.LastIndexOf('.') + 1)..].Replace("[0]", "", StringComparison.Ordinal);

    private static string Short(string text) => text.Length <= 60 ? text : text[..60] + "…";

    /// <summary>Store what one script wrote; null when all of it was, else why not (the caller puts the data back).</summary>
    private static string? Store(PdfDocument document, XfaFillSession session, XfaEventRun run, List<string> notes)
    {
        if (run.Records.Count > 0 && XfaStaticDataSync.WriteRecords(document, run.Records, notes.Add) is { } unwritten)
            return unwritten;
        foreach (var change in run.Rows)
        {
            if (XfaStaticDataSync.WriteInstances(document, change.Expressions, change.Add, notes.Add, byScript: true) is { } refusal)
            {
                // The reason names the row by its whole path, for whoever asked by path.
                var why = change.Expressions.Find(e => refusal.StartsWith($"'{e}': ", StringComparison.Ordinal)) is { } named ? refusal[(named.Length + 4)..] : refusal;
                return $"it {(change.Add ? "adds" : "removes")} a row of '{LastName(change.Expressions[0])}': {why}";
            }
        }
        session.Presence = XfaScriptState.AfterMoves(session.Presence, run.Moved);

        var writes = new List<(XfaFieldInfo Info, string? Data)>();
        foreach (var (path, old, value) in run.Values)
        {
            if (session.Find(path) is not { } info)
                return $"'{path}' cannot be filled.";
            if (info.UiKind is "button" or "barcode" or "signature" or "imageEdit")
                return $"'{path}' takes no value.";
            if (info.Binding == XfaBindingKind.None && info.GroupSomPath == null)
                return $"the form has no place to save a value for '{path}'.";

            if (info.GroupSomPath is { } groupPath && info.UiKind == "checkButton")
            {
                // The members of a group are one value: switching the chosen one off clears it, and
                // switching off one that was not chosen changes nothing.
                if (session.Find(groupPath) is not { } group)
                    return $"'{groupPath}' cannot be filled.";
                if (value == info.OnValue)
                    writes.Add((group, value));
                else if (old == info.OnValue)
                    writes.Insert(0, (group, null));
                continue;
            }
            try
            {
                writes.Add((info, info.UiKind == "checkButton"
                    ? value == (info.OnValue ?? "1") ? value : null
                    : DataValue(session, info, value, path, held: true, notes)));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return ex.Message;
            }
        }

        foreach (var (info, data) in writes)
        {
            if (data != null && !IsXmlText(data))
                return $"the value for '{info.SomPath}' has a character XML cannot carry.";
            if (XfaStaticDataSync.WriteDynamic(document, info.SomPath, info.Node.Kind, data, notes.Add) is { } refusal)
                return refusal;
            session.KeepValue(info);
        }

        if (run.State.Count > 0)
        {
            var state = new Dictionary<string, string>(session.Presence, StringComparer.Ordinal);
            foreach (var (key, value) in run.State)
                state[key] = value;
            session.Presence = state;
        }
        return null;
    }

    /// <summary>#2690: what the field's <c>validate</c> scripts say about the value just stored, on the form just laid out.</summary>
    private static IReadOnlyList<string> RunChecks(XfaFillSession session, XfaFieldInfo info, string? data, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        var budget = new XfaBudget(XfaEventScripts.TimeLimit, cancellationToken, session.Scripts);
        foreach (var (script, message) in XfaEventScripts.Checks(session, info, data))
        {
            if (!session.Scripts.MayRun())
                break;
            try
            {
                if (!XfaScripts.RunCheck(session.Form, session.Libraries, script, data, budget, out var run))
                    problems.Add(message);
                session.TellMessages(run.Messages);
                if (run.Failure != null)
                    session.EventFailed(run.Failure);
            }
            catch (XfaLayoutException ex)
            {
                session.EventFailed($"validate on '{LastName(script.Path)}': {ex.Message}");
                break;
            }
        }
        return problems;
    }

    private static bool IsXmlText(string text)
    {
        try
        {
            XmlConvert.VerifyXmlChars(text);
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    /// <summary>
    /// Check <paramref name="value"/> against the field and write it into the datasets, without laying
    /// the form out again. Throws <see cref="InvalidOperationException"/> (read-only, refused by the
    /// write-back) or <see cref="ArgumentException"/> (a value the field does not take); the caller
    /// restores the packets. Returns the text stored; null when the field was cleared.
    /// </summary>
    private static string? WriteData(PdfDocument document, XfaFillSession session, XfaFieldInfo info, string? value, string name, bool held, List<string> notes)
    {
        var data = DataFor(session, info, value, name, held, notes);
        var refusal = XfaStaticDataSync.WriteDynamic(document, info.SomPath, info.Node.Kind, data, notes.Add);
        if (refusal != null)
            throw new InvalidOperationException($"Field '{name}' of the XFA form was not filled: {refusal}");
        session.KeepValue(info);
        return data;
    }

    /// <summary>The text to store for <paramref name="value"/>, or an exception as <see cref="WriteData"/> says.</summary>
    private static string? DataFor(XfaFillSession session, XfaFieldInfo info, string? value, string name, bool held, List<string> notes)
    {
        if (!info.Editable)
        {
            throw new InvalidOperationException(
                $"Field '{name}' of the XFA form cannot be filled: {string.Join("; ", info.ReadOnlyReasons)}.");
        }

        var data = DataValue(session, info, value, name, held, notes);
        if (data != null && !IsXmlText(data))
        {
            throw new ArgumentException(
                $"Field '{name}' belongs to an XFA form, whose data is XML; the value contains a " +
                "character XML cannot carry (a control character or an unpaired surrogate).",
                nameof(value));
        }
        return data;
    }

    /// <summary>
    /// #2031, decision 18: on reopening a form excise laid out, whose datasets still match the hash
    /// recorded with its widgets, a generated field whose <c>/V</c> differs from what the layout wrote
    /// was edited by another application after the save, and that edit is newer than the data. Each
    /// such value is written into the datasets the way a fill writes it (the same checks), and reported;
    /// one the field does not take is reported and left to the data. Returns whether the datasets
    /// changed (the caller then lays the form out again). A failure part-way restores the packets.
    /// </summary>
    internal static bool TakeWidgetEdits(PdfDocument document, XfaFillSession session)
    {
        if (document.GetAcroForm() is not { } form)
            return false;

        var undo = CarrierUndo.Capture(document);
        bool changed = false;
        try
        {
            foreach (var info in session.Fields)
            {
                // A calculated value is derived again on every layout (calculations run on reopen too, and a
                // script may read the clock), so its /V is no record of an edit.
                if (info.InPageArea || info.HasCalculate || form.FindField(info.SomPath) is not { } field
                    || !IsGenerated(document, field))
                {
                    continue;
                }
                var shown = XfaWidgetWriter.ValueText(document, field.RawDictionary.GetOptional("V"));
                var laidOut = XfaWidgetWriter.ValueText(document, XfaWidgetWriter.ValueEntry(info));
                if (shown == laidOut)
                    continue;

                var notes = new List<string>();
                try
                {
                    WriteData(document, session, info, shown, info.SomPath, held: true, notes);
                    changed = true;
                    session.Note($"XFA: the value of '{info.SomPath}' was changed by another application after excise " +
                                 "saved the form; it was written into the form data");
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                {
                    session.Note($"XFA: the value of '{info.SomPath}' was changed by another application after excise " +
                                 $"saved the form and was not taken ({ex.Message}); the form data's value is shown");
                }
                foreach (var note in notes)
                    session.Note(note);
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            undo.Restore(document);
            throw;
        }
        return changed;
    }

    /// <summary>
    /// #2030: what the form overlay says about <paramref name="field"/> when excise generated it for a
    /// dynamic XFA form: why it is read-only, and its validation hints (<see cref="XfaValidation"/>).
    /// Null for any other field, and for a field object a later fill replaced.
    /// </summary>
    public static XfaFieldEditInfo? Describe(PdfDocument document, PdfField field)
    {
        if (!PdfXfaLayout.HasXfaEntry(document) || !IsGenerated(document, field))
            return null;
        if (document.XfaFillSession?.Find(field.FullName) is not { } info)
        {
            return new XfaFieldEditInfo(
                new[] { $"the form excise saved cannot be filled again: {document.XfaFillRefusal ?? "it was not laid out on open"}" },
                Array.Empty<string>());
        }
        if (info.UiKind == "button")
            return new XfaFieldEditInfo(info.WhyNoPress is { } reason ? [reason] : [], [], info.UiRect?.ToPdfRectangle(), info.Label);
        return new XfaFieldEditInfo(info.ShownReadOnlyReasons, info.Editable ? XfaValidation.Hints(info) : Array.Empty<string>(),
            info.UiRect?.ToPdfRectangle(), info.Label);
    }

    /// <summary>
    /// #2033: the text the page draws for <paramref name="field"/>, a plain-text field of this session's
    /// fill: its canonical value through the format picture (<see cref="XfaFieldPictures.Display"/>), so
    /// the form overlay shows what the page shows. Null for any other field and for rich text.
    /// </summary>
    public static string? DisplayText(PdfDocument document, PdfField field)
    {
        if (!PdfXfaLayout.HasXfaEntry(document) || document.XfaFillSession?.Find(field.FullName) is not { } info
            || info.Node.RichValue != null)
            return null;
        return XfaFieldPictures.Display(info.Node.Element, info.Node.Value);
    }

    /// <summary>
    /// #2030: the validation tests the value just stored in the generated field
    /// <paramref name="fullName"/> fails (<see cref="XfaValidation.Problems"/>); empty for any other
    /// field. With them, what the form's own check said of the last fill (#2690). Warnings only: the value is stored and the document saves either way.
    /// </summary>
    public static IReadOnlyList<string> ValidationWarnings(PdfDocument document, string fullName, string? value)
    {
        if (!PdfXfaLayout.HasXfaEntry(document) || document.XfaFillSession?.Find(fullName) is not { Editable: true } info)
            return Array.Empty<string>();
        // #2636: the tests are about the value, not how it was written.
        if (info.Node.Kind == XfaNodeKind.Field && value != null
            && XfaTypedValue.TryRead(info.Node.Element, value, held: false, out var canonical, out _))
            value = canonical;
        return [.. XfaValidation.Problems(info, value), .. document.XfaFillSession.LastCheckProblems];
    }

    /// <summary>
    /// #2030: <paramref name="field"/> belongs to the fill session of a dynamic XFA form, generated by
    /// this session's layout or replaced by a later fill. A fill replaces every generated field, so a
    /// caller that keeps a field object (an undo step) reads the field again by name.
    /// </summary>
    public static bool IsSessionField(PdfDocument document, PdfField field)
        => PdfXfaLayout.HasXfaEntry(document) && document.XfaFillSession?.Find(field.FullName) != null;

    /// <summary>
    /// #2030: the form overlay offers an input for this generated field: it belongs to this session's
    /// fill session (rebuilt when a form excise saved is reopened, #2031), and it has a widget a reader shows, with an area (a hidden field's one widget is
    /// hidden and zero-size, #2028). Read-only fields are offered too, disabled, so the reason can be read.
    /// </summary>
    public static bool OffersInput(PdfDocument document, PdfField field)
    {
        if (!IsSessionField(document, field) || field.Rect is not { Width: > 0, Height: > 0 })
            return false;
        return field.WidgetDictionaries.Any(w =>
            document.Resolve(w.GetOptional("F") ?? PdfNull.Instance) is not PdfObject f
            || !f.TryGetNumber(out var flags)
            || ((int)flags & 2) == 0);
    }

    /// <summary>
    /// Resolve a SOM expression a user typed (<c>form1.Page1.Name</c>, indices optional and 0 by default,
    /// <c>xfa.form.</c>, <c>$form.</c> or <c>form.</c> in front, p72-73, p87) to the full name of the field
    /// excise generated for it; null when it names no field or exclusion group of the form.
    /// </summary>
    public static string? ResolveSomPath(PdfDocument document, string expression)
    {
        if (document.XfaFillSession is not { } session)
            return null;
        var chain = XfaFormSom.ResolveChain(session.Form, NormalizeExpression(expression));
        if (chain == null)
            return null;
        var target = chain[^1];
        return session.Fields.FirstOrDefault(f => !f.InPageArea && ReferenceEquals(f.Node, target))?.SomPath;
    }

    /// <summary><c>xfa.form.</c> or <c>$form.</c> in front of a typed SOM expression read as <c>form.</c> (p72-73, p87).</summary>
    private static string NormalizeExpression(string expression)
    {
        var text = expression.Trim();
        foreach (var prefix in new[] { "xfa.form.", "$form." })
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal))
                return "form." + text[prefix.Length..];
        }
        return text;
    }

    /// <summary>
    /// #2032: add an instance of the repeating subform each of <paramref name="expressions"/> names (SOM
    /// expressions, indices optional) after its last one, as the instance manager's <c>addInstance</c>
    /// does, and lay the form out once. Throws <see cref="InvalidOperationException"/> when the form
    /// cannot be filled or a subform takes no more instances; the document is then unchanged.
    /// </summary>
    public static void AddInstances(PdfDocument document, IReadOnlyList<string> expressions) => ChangeInstances(document, expressions, add: true);

    /// <summary>
    /// #2032: remove each instance of a repeating subform <paramref name="expressions"/> name, every index
    /// read against the form as it is before the change, and lay the form out once; as
    /// <see cref="AddInstances"/>.
    /// </summary>
    public static void RemoveInstances(PdfDocument document, IReadOnlyList<string> expressions) => ChangeInstances(document, expressions, add: false);

    /// <summary>#2032: <see cref="AddInstances"/> for one subform.</summary>
    public static void AddInstance(PdfDocument document, string expression) => ChangeInstances(document, new[] { expression }, add: true);

    /// <summary>#2032: <see cref="RemoveInstances"/> for one instance.</summary>
    public static void RemoveInstance(PdfDocument document, string expression) => ChangeInstances(document, new[] { expression }, add: false);

    private static void ChangeInstances(PdfDocument document, IReadOnlyList<string> expressions, bool add)
    {
        if (document.XfaFillSession is { } own)
            own.Scripts = new XfaScriptClock(CancellationToken.None);
        ChangeInstances(document, expressions, add, CancellationToken.None);
    }

    internal static void ChangeInstances(PdfDocument document, IReadOnlyList<string> expressions, bool add, CancellationToken cancellationToken)
    {
        if (expressions.Count == 0)
            return;
        var verb = add ? "added" : "removed";
        if (document.XfaFillSession is not { } session)
        {
            throw new InvalidOperationException(
                $"No instance of the XFA form was {verb}: {document.XfaFillRefusal ?? "the document is not a dynamic XFA form excise laid out"}.");
        }

        var undo = CaptureData(document);
        var notes = new List<string>();
        var refusal = XfaStaticDataSync.WriteInstances(document, expressions.Select(NormalizeExpression).ToList(), add, notes.Add);
        if (refusal != null)
        {
            undo.PutBack(document);
            throw new InvalidOperationException($"No instance of the XFA form was {verb}: {refusal}");
        }

        if (!add)
            session.Presence = WithoutInstances(session, expressions);

        IReadOnlyList<string> layoutNotes;
        try
        {
            layoutNotes = PdfXfaLayout.Relayout(document, session, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            undo.PutBack(document);
            throw new InvalidOperationException($"No instance of the XFA form was {verb}: {ex.Message}", ex);
        }

        foreach (var note in notes.Concat(layoutNotes))
            session.Note(note);
    }

    /// <summary>
    /// <see cref="XfaFillSession.Presence"/> after the instances <paramref name="expressions"/> name are gone:
    /// theirs is dropped, and the instances after each move up one index.
    /// </summary>
    private static IReadOnlyDictionary<string, string> WithoutInstances(XfaFillSession session, IReadOnlyList<string> expressions)
    {
        if (session.Presence.Count == 0)
            return session.Presence;
        var paths = XfaFormSom.Paths(session.Form, new XfaBudget(XfaEventScripts.TimeLimit, CancellationToken.None));
        var removed = new List<(string Stem, int Index)>();
        foreach (var expression in expressions)
        {
            if (XfaFormSom.ResolveChain(session.Form, NormalizeExpression(expression)) is { } chain
                && paths.TryGetValue(chain[^1], out var path) && path.EndsWith(']'))
            {
                var stem = path[..(path.LastIndexOf('[') + 1)];
                removed.Add((stem, IndexAt(path, stem.Length)));
            }
        }

        var presence = session.Presence;
        foreach (var (stem, index) in removed.OrderByDescending(r => r.Index))
        {
            var kept = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (path, value) in presence)
            {
                var at = path.StartsWith(stem, StringComparison.Ordinal) ? IndexAt(path, stem.Length) : -1;
                if (at > index)
                    kept[stem + (at - 1).ToString(CultureInfo.InvariantCulture) + path[path.IndexOf(']', stem.Length)..]] = value;
                else if (at != index)
                    kept[path] = value;
            }
            presence = kept;
        }
        return presence;

        // A path read from a file may not be one excise wrote (XfaWidgetWriter.ReadPresence): -1, left as it is.
        static int IndexAt(string path, int start)
        {
            var end = path.IndexOf(']', start);
            return end > start && int.TryParse(path.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                ? index
                : -1;
        }
    }

    /// <summary>
    /// #2032: the repeating subforms of the form laid out in this session (an <c>occur</c> whose max is
    /// above its min, p786), each with its instances and what <see cref="AddInstance"/> and
    /// <see cref="RemoveInstance"/> would accept: the same resolution and checks, so a caller that
    /// enables its controls from <see cref="XfaRepeatingSection.CanAdd"/> and
    /// <see cref="XfaRepeatingSection.CanRemove"/> never offers a change the write refuses. A section
    /// whose instances cannot be managed (nameless, <c>match="none"</c>, global, read-only, a signed
    /// form) is listed with its reason. Empty when the document has no fill session.
    /// </summary>
    public static IReadOnlyList<XfaRepeatingSection> RepeatingSections(PdfDocument document)
    {
        if (document.XfaFillSession is not { } session)
            return Array.Empty<XfaRepeatingSection>();
        string? signed = XfaPackets.TryRead(document, out var packets, out _) && packets!.HasXmlSignature
            ? "the form carries an XML signature, whose signed data must not change (XFA 3.3 p559)."
            : null;
        var paths = XfaFormSom.Paths(session.Form, new XfaBudget(TimeSpan.FromSeconds(10), CancellationToken.None));
        var sections = new List<XfaRepeatingSection>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Visit(session.Form, string.Empty);
        return sections;

        void Visit(XfaFormNode node, string enteredPath)
        {
            if (paths.TryGetValue(node, out var own) && own.Length > 0)
                enteredPath = own;
            foreach (var element in RepeatingChildren(node.Element))
            {
                var instances = node.Children.Where(c => ReferenceEquals(c.Element, element)).ToList();
                var name = element.Attr("name");
                string expression = instances.Count > 0 && paths.TryGetValue(instances[0], out var first)
                    ? first
                    : string.IsNullOrEmpty(name) ? string.Empty : (enteredPath.Length == 0 ? name : enteredPath + "." + name);
                if (expression.Length == 0 || !seen.Add(expression))
                    continue;
                if (!XfaStaticDataSync.QueryInstances(session.Form, NormalizeExpression(expression), out var count, out var min, out var max, out var refusal))
                {
                    (min, max, _) = XfaMerge.Occur(element);
                    count = instances.Count;
                    refusal = "the subform has no name excise can address.";
                }
                var listed = instances
                    .Select((instance, i) => paths.TryGetValue(instance, out var path)
                        ? Instance(session, path, i)
                        : null)
                    .OfType<XfaSectionInstance>()
                    .ToList();
                sections.Add(new XfaRepeatingSection(
                    string.IsNullOrEmpty(name) ? "(unnamed section)" : name, expression, count, min, max,
                    signed ?? (listed.Count == count ? refusal : refusal ?? "its rows have no name excise can address."), listed));
            }
            foreach (var child in node.Children)
            {
                if (child.IsContainer)
                    Visit(child, enteredPath);
            }
        }

        static IEnumerable<System.Xml.Linq.XElement> RepeatingChildren(System.Xml.Linq.XElement container)
        {
            foreach (var child in container.Elements())
            {
                if (child.Name.LocalName == "subformSet")
                {
                    foreach (var inner in RepeatingChildren(child))
                        yield return inner;
                }
                else if (child.Name.LocalName == "subform" && child.Child("occur") != null
                         && XfaMerge.Occur(child) is var (min, max, _) && max != min)
                {
                    yield return child;
                }
            }
        }

        static XfaSectionInstance Instance(XfaFillSession session, string path, int index)
        {
            int page = -1;
            PdfPageRect? area = null;
            foreach (var field in session.Fields)
            {
                if (field.InPageArea || field.PageIndex < 0 || !field.SomPath.StartsWith(path + ".", StringComparison.Ordinal))
                    continue;
                if (page < 0)
                    page = field.PageIndex;
                if (field.PageIndex == page && field.Rect is { } rect)
                    area = area is { } so ? Union(so, rect) : rect;
            }
            return new XfaSectionInstance(path, index, page, area);
        }

        static PdfPageRect Union(PdfPageRect a, PdfPageRect b)
        {
            double x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
            return new PdfPageRect(a.PageNumber, x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Y2, b.Y2) - y, a.Space, a.UnitsPerPoint);
        }
    }

    /// <summary>
    /// #2032: the XFA packets as they are now, for <see cref="RestoreData"/>. An undo of a row change
    /// puts the data back exactly (a removed row's values and its place), which adding a row again
    /// could not.
    /// </summary>
    public static XfaDataSnapshot CaptureData(PdfDocument document) => new(CarrierUndo.Capture(document), document.XfaFillSession?.Presence, document.XfaFillSession?.Libraries);

    /// <summary>
    /// #2032: put the XFA packets back as <paramref name="snapshot"/> holds them and lay the form out
    /// once, as a row change does. Throws <see cref="InvalidOperationException"/> when the document has
    /// no fill session or the layout fails; the document is then unchanged.
    /// </summary>
    public static void RestoreData(PdfDocument document, XfaDataSnapshot snapshot)
    {
        if (document.XfaFillSession is not { } session)
            throw new InvalidOperationException($"The XFA form data was not restored: {document.XfaFillRefusal ?? "the document is not a dynamic XFA form excise laid out"}.");
        session.Scripts = new XfaScriptClock(CancellationToken.None);
        var current = CaptureData(document);
        snapshot.PutBack(document);
        IReadOnlyList<string> layoutNotes;
        try
        {
            layoutNotes = PdfXfaLayout.Relayout(document, session);
        }
        catch (InvalidOperationException ex)
        {
            current.PutBack(document);
            throw new InvalidOperationException($"The XFA form data was not restored: {ex.Message}", ex);
        }
        foreach (var note in layoutNotes)
            session.Note(note);
    }

    /// <summary>A widget of <paramref name="field"/> is listed in a page's generated-widget record (#2028).</summary>
    private static bool IsGenerated(PdfDocument document, PdfField field)
    {
        var mine = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance) { field.RawDictionary };
        var numbers = new HashSet<int>();
        foreach (var widget in field.WidgetDictionaries)
        {
            mine.Add(widget);
            if (widget.ObjectNumber is { } n)
                numbers.Add(n);
        }
        if (field.RawDictionary.ObjectNumber is { } own)
            numbers.Add(own);

        foreach (var page in document.Pages)
        {
            if (XfaWidgetWriter.Record(document, page) is not { } record
                || document.Resolve(record.GetOptional(XfaWidgetWriter.WidgetsKey) ?? PdfNull.Instance) is not PdfArray listed)
            {
                continue;
            }
            foreach (var item in listed)
            {
                if ((item is PdfReference r && numbers.Contains(r.ObjectNum))
                    || (document.Resolve(item) is PdfDictionary d && mine.Contains(d)))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// The text to store for a user value, checked against the field; null clears (the empty data value,
    /// a check button off). Throws <see cref="ArgumentException"/> for a value the field does not take.
    /// </summary>
    private static string? DataValue(XfaFillSession session, XfaFieldInfo info, string? value, string name, bool held, List<string> notes)
    {
        var text = value?.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        switch (info.UiKind)
        {
            case "checkButton":
                {
                    var on = info.OnValue ?? "1";
                    if (string.IsNullOrEmpty(text) || text == "Off" || text == info.OffValue)
                        return null;
                    if (text == on || text == XfaWidgetWriter.StateName(on))
                        return on;
                    throw new ArgumentException(
                        $"Field '{name}' is a check box: use its on value \"{on}\", or \"Off\" (or its off value \"{info.OffValue}\") to clear it.");
                }

            case "exclGroup":
                {
                    if (string.IsNullOrEmpty(text) || text == "Off")
                        return null;
                    var members = session.Fields
                        .Where(m => m.GroupSomPath == info.SomPath && m.UiKind == "checkButton" && m.OnValue != null)
                        .ToList();
                    var chosen = members.FirstOrDefault(m => m.OnValue == text || XfaWidgetWriter.StateName(m.OnValue!) == text);
                    if (chosen != null)
                        return chosen.OnValue;
                    throw new ArgumentException(
                        $"Field '{name}' is a group of radio buttons: use one of " +
                        string.Join(", ", members.Select(m => $"\"{m.OnValue}\"").Distinct()) + ", or \"Off\" to clear it.");
                }

            case "choiceList":
                {
                    if (string.IsNullOrEmpty(text))
                        return string.Empty;
                    var values = info.MultiSelect ? text.Split('\n') : new[] { text };
                    var saved = values.Select(v => ChoiceSaveValue(info, v, name)).ToList();
                    return string.Join("\n", saved);
                }

            default:
                return TextValue(info, text, name, held, notes);
        }
    }

    private static string ChoiceSaveValue(XfaFieldInfo info, string value, string name)
    {
        if (info.Items.Count == 0)
            return value;
        // XfaItem is a value type: test for a match, never for a non-null FirstOrDefault.
        if (info.Items.Any(i => i.Save == value))
            return value;
        foreach (var item in info.Items)
        {
            if (item.Display == value)
                return item.Save;
        }
        if (info.Node.Element.Child("ui")?.Child("choiceList").AttrOr("textEntry", "0") == "1")
            return value;
        var shown = info.Items.Take(8).Select(i => i.Save == i.Display ? $"\"{i.Save}\"" : $"\"{i.Save}\" ({i.Display})");
        throw new ArgumentException(
            $"Value '{value}' is not one of the items of the XFA choice list '{name}'. Allowed: " +
            string.Join(", ", shown) + (info.Items.Count > 8 ? $", ... ({info.Items.Count} items)" : string.Empty));
    }

    private static string TextValue(XfaFieldInfo info, string? text, string name, bool held, List<string> notes)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        if (!info.Multiline && text.Contains('\n', StringComparison.Ordinal))
            throw new ArgumentException($"Field '{name}' holds one line; the value contains a line break.");
        int? limit = info.CombCells > 0 ? info.CombCells : info.MaxChars is > 0 and var m ? m : null;
        if (limit is { } max && text.Length > max)
            throw new ArgumentException($"Field '{name}' takes at most {max} characters; the value has {text.Length}.");

        if (info.BindPicture is { } picture)
        {
            if (!picture.TryLocalize(text, held, out var local, out var fits, out var error))
                throw new ArgumentException($"Field '{name}': {error}.");
            if (!fits)
                notes.Add($"XFA: '{name}' holds {local}, which does not fit the form's picture {picture.Source}; it is stored as a plain value");
            return local;
        }

        // p163 Rule 2: without a bind picture the data holds the canonical value.
        if (!XfaTypedValue.TryRead(info.Node.Element, text, held, out var canonical, out var problem))
            throw new ArgumentException($"Field '{name}': {problem}.");
        return canonical;
    }

    /// <summary>
    /// The XFA packets as they were before a fill: the <c>/XFA</c> entry, the packet array's items and
    /// every packet stream's bytes. A refused or failed fill puts them back, so the datasets never hold
    /// a value the pages do not show.
    /// </summary>
    internal sealed class CarrierUndo
    {
        private readonly PdfDictionary? _acroForm;
        private readonly PdfObject? _entry;
        private readonly List<PdfObject>? _items;
        private readonly List<(PdfStream Stream, byte[] Bytes)> _streams = new();

        private CarrierUndo(PdfDocument document)
        {
            _acroForm = document.Resolve(document.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance) as PdfDictionary;
            _entry = _acroForm?.GetOptional("XFA");
            var xfa = _entry == null ? null : document.Resolve(_entry);
            if (xfa is PdfStream single)
            {
                _streams.Add((single, single.DecodedData));
            }
            else if (xfa is PdfArray array)
            {
                _items = array.ToList();
                foreach (var item in array)
                {
                    if (document.Resolve(item) is PdfStream stream)
                        _streams.Add((stream, stream.DecodedData));
                }
            }
        }

        public static CarrierUndo Capture(PdfDocument document) => new(document);

        /// <summary>The document's packets are still these, byte for byte.</summary>
        public bool IsCurrent(PdfDocument document)
        {
            var now = new CarrierUndo(document);
            return ReferenceEquals(now._acroForm, _acroForm) && ReferenceEquals(now._entry, _entry)
                && (now._items ?? []).SequenceEqual(_items ?? [], ReferenceEqualityComparer.Instance)
                && now._streams.Count == _streams.Count
                && now._streams.Zip(_streams).All(p => ReferenceEquals(p.First.Stream, p.Second.Stream) && ReferenceEquals(p.First.Bytes, p.Second.Bytes));
        }

        public void Restore(PdfDocument document)
        {
            if (_acroForm == null || _entry == null)
                return;
            _acroForm["XFA"] = _entry;
            if (_items != null && document.Resolve(_entry) is PdfArray array)
            {
                array.Clear();
                foreach (var item in _items)
                    array.Add(item);
            }
            foreach (var (stream, bytes) in _streams)
            {
                if (!ReferenceEquals(stream.DecodedData, bytes))
                    stream.DecodedData = bytes;
            }
        }
    }
}

/// <summary>#2032: the form data of a document at one moment (<see cref="XfaDynamicFill.CaptureData"/>).</summary>
internal sealed class XfaDataSnapshot
{
    private readonly XfaDynamicFill.CarrierUndo _carrier;
    private readonly IReadOnlyDictionary<string, string>? _presence;
    private readonly XfaLibraries? _libraries;

    internal XfaDataSnapshot(XfaDynamicFill.CarrierUndo carrier, IReadOnlyDictionary<string, string>? presence, XfaLibraries? libraries)
    {
        _carrier = carrier;
        _presence = presence;
        _libraries = libraries?.Copy();
    }

    /// <summary>Whether the document's form data is still what this holds.</summary>
    internal bool IsCurrent(PdfDocument document) =>
        _carrier.IsCurrent(document) && ReferenceEquals(document.XfaFillSession?.Presence, _presence);

    /// <summary>Put the packets back, and what scripts had shown or hidden (#2690), without laying the form out.</summary>
    internal void PutBack(PdfDocument document)
    {
        _carrier.Restore(document);
        if (_presence != null && document.XfaFillSession is { } session)
        {
            session.Presence = _presence;
            session.Libraries = _libraries?.Copy() ?? new XfaLibraries();
        }
    }
}

/// <summary>
/// #2032: one repeating subform of a laid-out dynamic XFA form (<see cref="XfaDynamicFill.RepeatingSections"/>).
/// <see cref="Expression"/> names it for <see cref="XfaDynamicFill.AddInstance"/>; <see cref="Max"/> is -1
/// when it has no upper bound; <see cref="Refusal"/> says why no instance can be added or removed.
/// </summary>
internal sealed record XfaRepeatingSection(
    string Name, string Expression, int Count, int Min, int Max, string? Refusal, IReadOnlyList<XfaSectionInstance> Instances)
{
    /// <summary>An instance can be added: the section is managed and below its occur max.</summary>
    public bool CanAdd => Refusal == null && (Max < 0 || Count < Max);

    /// <summary>An instance can be removed: the section is managed and above its occur min.</summary>
    public bool CanRemove => Refusal == null && Count > Min;
}

/// <summary>One instance of an <see cref="XfaRepeatingSection"/>: its SOM path (for <see cref="XfaDynamicFill.RemoveInstance"/>), 0-based index and page (-1 when it shows no field), and the area its fields cover on that page.</summary>
internal sealed record XfaSectionInstance(string SomPath, int Index, int PageIndex, PdfPageRect? Area);
