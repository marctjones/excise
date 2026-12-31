using System.Xml.Linq;
using Excise.Objects;
using Excise.Xfa.FormCalc;
using Excise.XfaJavaScript;

namespace Excise.Xfa;

/// <summary>
/// Runs a dynamic form's <c>initialize</c>, <c>calculate</c> and <c>ready</c> scripts against the merged form,
/// before layout (#1570): FormCalc, and the JavaScript <see cref="Excise.XfaJavaScript.JsEngine"/> takes (#2754). Called from the layout pipeline of <see cref="PdfXfaLayout"/> only: at open
/// (<see cref="PdfXfaLayout.ApplyXfaLayout"/>, which the GUI and <c>fill-form</c> call) and when a filled
/// form is laid out again (<c>PdfXfaLayout.Relayout</c>, #2029). Redaction, save, print-copy creation and
/// every other command never run a script.
/// </summary>
/// <remarks>
/// A script can write a field's value, any object's presence, the color of a field's or
/// label's text, and labels on the form's data (<c>$record</c> values and <c>typeName</c>, #2633).
/// Each script
/// is a transaction: if it fails, whatever it wrote is undone and it is reported, and the rest carry on.
/// What JavaScript can reach is in <c>XfaScripts.JavaScript.cs</c>. <c>ready</c> scripts run in JavaScript only.
/// A field's own change, click, exit and validate scripts run after a person fills
/// it (#2690, <see cref="XfaEventScripts"/>); no other event runs. The scripts here run again in every layout,
/// also the ones Acrobat runs once: a value a person has given since is put back over theirs.
/// </remarks>
internal static partial class XfaScripts
{
    /// <summary>Calculate passes before giving up on a form whose values keep changing.</summary>
    internal const int MaxCalculatePasses = 10;

    /// <summary>Scripts run for one form, in total.</summary>
    internal const int MaxScriptRuns = 20_000;

    /// <summary>Wall-clock time for all scripts of one form.</summary>
    internal static readonly TimeSpan TotalTimeLimit = TimeSpan.FromSeconds(5);

    /// <param name="libraries">The form's own functions; what the scripts leave in them stays.</param>
    /// <param name="state">What event scripts changed (<see cref="XfaScriptState"/>); a calculation may still change it.</param>
    /// <param name="pageCount">What <c>xfa.layout.pageCount()</c> answers; without it a script cannot ask.</param>
    /// <param name="dataRoot">The datasets root a calculation may label through <c>$record</c> (#2633).</param>
    public static void Run(XfaFormNode root, XfaLibraries libraries, XfaBudget budget, XfaReport report,
        IReadOnlyDictionary<string, string>? state = null, XfaPageCount? pageCount = null, XElement? dataRoot = null)
    {
        using var counting = budget.Scripts.Count();
        var runs = 0;
        var model = new ScriptModel(root, report, pageCount: pageCount, dataRoot: dataRoot)
        {
            Libraries = libraries.HasOpened ? libraries.Fresh() : libraries,
            CheckDeadline = () => CheckDeadline(budget),
            Clock = budget.Scripts,
        };
        var filled = XfaScriptState.FilledValues(root, state, budget);

        bool CanRun()
        {
            budget.Tick();
            if (runs >= MaxScriptRuns) { report.Note($"{XfaReport.LimitNote} stopped after {MaxScriptRuns} scripts"); return false; }
            if (!budget.Scripts.MayRun()) { report.Note($"{XfaReport.LimitNote} {budget.Scripts.Ended}"); return false; }
            return true;
        }

        // An event's scripts, in document order. False when a limit ended the scripts of the whole form.
        bool Fire(string activity, string? of = null)
        {
            foreach (var node in model.Nodes)
            {
                foreach (var ev in node.Form!.Element.ChildrenNamed("event"))
                {
                    if (ev.AttrOr("activity", "") != activity || (of != null && ev.AttrOr("ref", "$") != of)
                        || (of != null ? ClientSource(ev.Child("script")) : Source(ev.Child("script"))) is not { } source
                        || (of != null && !source.JavaScript))
                        continue;
                    if (!CanRun()) return false;
                    runs++;
                    RunOne(model, node, source, activity, budget, report, store: false, out _);
                }
            }
            return true;
        }

        // calculate, until the values settle. A script that failed is not run again.
        var failed = new HashSet<ScriptNode>();
        bool Calculate()
        {
            var seen = new List<XfaNodeState[]>();
            for (var pass = 1; pass <= MaxCalculatePasses; pass++)
            {
                var changed = false;
                foreach (var node in model.Nodes)
                {
                    var calc = node.Form!.Element.Child("calculate");
                    if (calc == null || failed.Contains(node) || calc.AttrOr("override", "error") == "disabled"
                        || Source(calc.Child("script")) is not { } source)
                        continue;
                    if (!CanRun()) return false;
                    runs++;
                    if (RunOne(model, node, source, "calculate", budget, report, store: node.Form!.Kind == XfaNodeKind.Field, out var ok))
                        changed = true;
                    if (!ok) failed.Add(node);
                }
                if (!changed) return true;
                // The same values as after an earlier pass: the calculations set each other off for ever.
                var state = model.Nodes.ConvertAll(n => XfaNodeState.Of(n.Form!)).ToArray();
                if (!model.RecordChanged && seen.Find(s => s.AsSpan().SequenceEqual(state)) != null)
                {
                    var names = model.Nodes.Where((n, i) => seen[^1][i] != state[i]).Select(n => $"'{n.Name}'").Distinct().Take(3);
                    report.Note($"{XfaReport.LimitNote} calculations go round in a circle and never settle ({string.Join(", ", names)})");
                    return true;
                }
                seen.Add(state);
                if (pass == MaxCalculatePasses)
                    report.Note($"{XfaReport.LimitNote} calculations were still changing after {MaxCalculatePasses} passes");
            }
            return true;
        }

        // The form's own scripts first, then what was answered since, then the calculations on both.
        StartLibraries(model, budget);
        bool more = Fire("initialize");
        if (more && HasReady(model, "$form"))
            more = Calculate() && Fire("ready", "$form");
        foreach (var (node, held) in filled)
            held.PutValueBack(node);
        if (state != null)
            XfaScriptState.Apply(root, state, budget);
        model.Libraries = libraries;
        libraries.HasOpened = true;
        if (more && Calculate())
            Fire("ready", "$layout");
    }

    /// <summary>Start the form's own scripts, whose variables may take over answers as they are when the form opens.</summary>
    private static void StartLibraries(ScriptModel model, XfaBudget budget)
    {
        foreach (var node in model.Nodes)
        {
            foreach (var script in node.Form!.Element.Child("variables")?.ChildrenNamed("script") ?? [])
            {
                if (ClientSource(script) is not { JavaScript: true } || !budget.Scripts.MayRun())
                    continue;
                // One that does not run is reported by the scripts that use it.
                Attempt(model, budget, $"the form's own script '{script.AttrOr("name", "")}'", () =>
                {
                    if (!JsEngine.Start(model.Library(node, script), new JavaScriptHost(model, node), LimitsFor(budget.Scripts), budget.Scripts.Stop).Ran)
                        throw new FormCalcRuntimeException("it did not run.");
                });
                budget.CheckTimeAndCancellation();
            }
        }
    }

    private static bool HasReady(ScriptModel model, string of) => model.Nodes.Exists(n => n.Form!.Element.ChildrenNamed("event")
        .Any(e => e.AttrOr("activity", "") == "ready" && e.AttrOr("ref", "$") == of && Source(e.Child("script")) is { JavaScript: true }));

    /// <summary>Whether a page area has JavaScript that runs, so that its content can differ from page to page (#2754).</summary>
    public static bool HasPageScripts(XElement pageArea) => pageArea.Descendants().Any(e =>
        (e.Name.LocalName == "calculate" || (e.Name.LocalName == "event" && e.AttrOr("activity", "") is "initialize" or "ready"))
        && Source(e.Child("script")) is { JavaScript: true });

    /// <summary>
    /// Run the JavaScript of one page's header and footer, which mostly writes "Page 2 of 7" (#2754). Its
    /// FormCalc doesn't run. The form's body is not in its reach.
    /// </summary>
    public static void RunPageArea(XfaFormNode area, XfaLibraries libraries, int page, XfaPageCount pageCount, XfaBudget budget, XfaReport report)
    {
        using var counting = budget.Scripts.Count();
        var model = new ScriptModel(area, report, pageCount: pageCount) { Libraries = libraries, PageNumber = page, CheckDeadline = () => CheckDeadline(budget), Clock = budget.Scripts };
        foreach (var activity in new[] { "initialize", "calculate", "ready" })
        {
            foreach (var node in model.Nodes)
            {
                foreach (var holder in activity == "calculate" ? node.Form!.Element.ChildrenNamed("calculate")
                    : node.Form!.Element.ChildrenNamed("event").Where(e => e.AttrOr("activity", "") == activity))
                {
                    if (Source(holder.Child("script")) is not { JavaScript: true } source)
                        continue;
                    if (!budget.Scripts.MayRun())
                    {
                        report.Note($"{XfaReport.LimitNote} {budget.Scripts.Ended}");
                        return;
                    }
                    RunOne(model, node, source, activity, budget, report,
                            store: activity == "calculate" && node.Form.Kind == XfaNodeKind.Field, out _);
                }
            }
        }
    }

    /// <summary>The script when it is in a language excise runs, FormCalc being the default, else null.</summary>
    private static XfaScriptSource? Source(XElement? script)
    {
        if (script == null || string.IsNullOrWhiteSpace(script.Value)) return null;
        var type = script.AttrOr("contentType", "application/x-formcalc");
        if (type.Contains("formcalc", StringComparison.OrdinalIgnoreCase)) return new XfaScriptSource(script.Value, JavaScript: false);
        return type.Contains("javascript", StringComparison.OrdinalIgnoreCase) ? new XfaScriptSource(script.Value, JavaScript: true) : null;
    }

    /// <summary>
    /// Run a script and what follows from it as one change to the form: when it fails, all of it is taken back.
    /// Null when it is done, else why not.
    /// </summary>
    private static ScriptFailure? Attempt(ScriptModel model, XfaBudget budget, string what, Action run)
    {
        budget.Scripts.Running = what;
        model.BeginScript();
        try
        {
            run();
            return null;
        }
        catch (Exception ex) when (ex is FormCalcSyntaxException or FormCalcRuntimeException)
        {
            model.AbortScript();
            budget.Scripts.MayRun();
            return new ScriptFailure($"{what}: {ex.Message}", Stopped: false);
        }
        catch (OperationCanceledException) when (!budget.Cancelled)
        {
            // Only the scripts were stopped, and MayRun keeps that for the layout.
            model.AbortScript();
            budget.Scripts.MayRun();
            return new ScriptFailure($"{what}: it was stopped.", Stopped: true);
        }
        catch (Exception ex) when (ex is OperationCanceledException or XfaLayoutException)
        {
            model.AbortScript();
            throw;
        }
        catch (Exception ex) when (ex is not XfaQuestionException && ExceptionPolicy.IsRecoverable(ex))
        {
            // A fault of Excise's own costs this script, not the form.
            model.AbortScript();
            budget.Scripts.MayRun();
            return new ScriptFailure($"{what}: excise could not run it ({ex.GetType().Name}).", Stopped: false);
        }
    }

    /// <param name="Stopped">The person, or the limit for all scripts together, ended it.</param>
    private sealed record ScriptFailure(string Why, bool Stopped);

    private static object? Evaluate(ScriptModel model, ScriptNode node, XfaScriptSource source, XfaBudget budget, EventObject? ev = null) =>
        source.JavaScript ? RunJavaScript(model, node, source.Text, budget.Scripts)
            : EvaluateFormula(source.Text, new Host(model, node, ev), budget.Scripts.Stop, model.CheckDeadline);

    /// <summary>Run one script of the form's opening; true when it changed the form.</summary>
    private static bool RunOne(ScriptModel model, ScriptNode node, XfaScriptSource source, string activity,
        XfaBudget budget, XfaReport report, bool store, out bool ok)
    {
        var failure = Attempt(model, budget, $"{activity} on '{node.Name}'", () =>
        {
            var answer = Evaluate(model, node, source, budget);
            if (!store || answer == null)
                return;
            // A calculation's result is the field's value. Most of those in JavaScript set the value themselves, and one that
            // sets something else ends with that value, which is not this field's.
            if (!source.JavaScript)
                model.Write(node, answer is double d ? FormCalcValue.NumberToText(d) : (string)answer);
            else if (!model.ChangedAnything && !node.SetValue(answer))
                throw new FormCalcRuntimeException("what it works out is not a value the field can hold.");
        });
        ok = failure == null;
        if (failure != null)
        {
            if (!failure.Stopped)
                report.ScriptFailed(failure.Why);
            return false;
        }
        report.ScriptRan(activity, (model.PageNumber == null ? (object)node.Form! : node.Form!.Element, source.Text));
        foreach (var message in model.Messages)
            report.Message(message);
        foreach (var note in model.Notes)
            report.Note(note);
        return model.HasChanged;
    }

    private static object? EvaluateFormula(string source, Host host, CancellationToken stop, Action checkDeadline) =>
        FormCalcValue.Scalar(FormCalcInterpreter.Evaluate(source, host, new FcLimits(), stop, checkDeadline));

    /// <summary>For a script that is running: the layout's limits, and the one all scripts share.</summary>
    private static void CheckDeadline(XfaBudget budget)
    {
        budget.CheckTimeAndCancellation();
        if (budget.Scripts.Remaining == TimeSpan.Zero)
            throw new FormCalcRuntimeException("The form's scripts exceeded their shared time limit.");
    }

    // Event scripts (#2690) ---------------------------------------------------------------------

    /// <summary>
    /// Properties real forms use that excise does not give a script. Reading one in an event script is an
    /// error; any other unknown name is an object that is not there, as in a calculation.
    /// </summary>
    private static readonly HashSet<string> UnsupportedProperties = new(StringComparer.Ordinal)
    {
        "access", "border", "caption", "editValue", "fillColor", "font", "fontColor", "formattedValue", "h", "index",
        "instanceIndex", "instanceManager", "isNull", "items", "mandatory", "mandatoryMessage", "margin", "maxH", "maxW",
        "minH", "minW", "parent", "relevant", "selectedIndex", "somExpression", "ui", "validationMessage", "value", "w", "x", "y",
    };

    private static FormCalcRuntimeException NotAvailable(string name) => new($"excise does not give scripts '{name}'.");

    /// <summary>The script when excise runs its language and it is meant to run here, not on a server.</summary>
    internal static XfaScriptSource? ClientSource(XElement? script) =>
        script?.AttrOr("runAt", "client") == "server" ? null : Source(script);

    /// <summary>An exclusion group's value: the on value of the member that is on, blank when none is.</summary>
    private static string? GroupValue(XfaFormNode group) =>
        group.Value ?? group.Children.FirstOrDefault(m => m.Kind == XfaNodeKind.Field
            && m.Value is { Length: > 0 } value && value == XfaValues.OnValue(m))?.Value;

    /// <summary>
    /// Run one event script on <paramref name="root"/>, a merged form with its calculations done. When it
    /// fails the form is as it was; else the form holds what it wrote, which the result lists.
    /// <paramref name="typed"/> is the entry as the person typed it; null when nothing was typed.
    /// </summary>
    public static XfaEventRun RunEvent(XfaFormNode root, XfaLibraries libraries, XfaEventScript script, string? newText, string? oldText,
        XfaBudget budget, string? typed = null, int? pages = null, Func<XElement, XfaFormNode>? newRow = null, XElement? data = null)
    {
        using var counting = budget.Scripts.Count();
        var paths = XfaFormSom.Paths(root, budget);
        var isChange = script.Activity == "change";
        var ev = new EventObject(newText ?? "", oldText ?? "") { IsChange = isChange, CanType = typed != null && isChange };
        var model = new ScriptModel(root, new XfaReport(), ev, dataRoot: data)
        {
            Libraries = libraries,
            Questions = budget.Scripts.Questions,
            ShownPages = pages,
            NewRow = newRow,
            CheckDeadline = () => CheckDeadline(budget),
            Clock = budget.Scripts,
        };
        if (TargetOf(model, ev, script, paths) is not { } node)
            return Gone(script);

        XfaEventRun? run = null;
        var failure = Attempt(model, budget, Name(script, node), () =>
        {
            string? left = null;
            if (script.Source.JavaScript)
                RunChange(out left);
            else
                Evaluate(model, node, script.Source, budget, ev);
            run = Outcome(model, paths, budget) with { Left = left == typed ? null : left };
        });
        return failure == null ? run! : XfaEventRun.Failed(failure.Why);

        // Most scripts only want to know what the field holds now. One that asks for the letter typed is undone and run for each letter.
        void RunChange(out string? textLeft)
        {
            textLeft = null;
            try
            {
                RunJavaScript(model, node, script.Source.Text, budget.Scripts);
                return;
            }
            catch (TypingWantedException)
            {
                model.AbortScript();
                model.BeginScript();
            }
            var typing = ev.Typing = new XfaTyping();
            textLeft = typing.Replay(ev.PrevText, typed!, () =>
            {
                CheckDeadline(budget);
                RunJavaScript(model, node, script.Source.Text, budget.Scripts);
            });
        }
    }

    /// <summary>
    /// Ask a <c>validate</c> script whether the form's value is good. Whatever it writes is undone. A script
    /// that gives no answer does not object. <paramref name="run"/> says why a script did not finish.
    /// </summary>
    public static bool RunCheck(XfaFormNode root, XfaLibraries libraries, XfaEventScript script, string? text, XfaBudget budget,
        out XfaEventRun run)
    {
        using var counting = budget.Scripts.Count();
        var paths = XfaFormSom.Paths(root, budget);
        var ev = new EventObject(text ?? "", text ?? "");
        var model = new ScriptModel(root, new XfaReport(), ev)
        {
            Libraries = libraries,
            Questions = budget.Scripts.Questions,
            CheckDeadline = () => CheckDeadline(budget),
            Clock = budget.Scripts,
        };
        if (TargetOf(model, ev, script, paths) is not { } node)
        {
            run = Gone(script);
            return true;
        }

        object? answer = null;
        XfaEventRun? done = null;
        var failure = Attempt(model, budget, Name(script, node), () =>
        {
            answer = Evaluate(model, node, script.Source, budget, ev);
            done = Outcome(model, paths, budget);
        });
        model.AbortScript();
        run = failure == null ? done! : XfaEventRun.Failed(failure.Why);
        if (failure != null || answer == null)
            return true;
        return script.Source.JavaScript
            ? answer switch { bool b => b, double d => d != 0 && !double.IsNaN(d), string s => s.Length > 0, _ => true }
            : FormCalcValue.IsTrue(answer);
    }

    /// <summary>The object the script belongs to, which <paramref name="ev"/> then speaks of; null when the form no longer has it.</summary>
    private static ScriptNode? TargetOf(ScriptModel model, EventObject ev, XfaEventScript script, IReadOnlyDictionary<XfaFormNode, string> paths)
    {
        if (model.Nodes.FirstOrDefault(n => paths.GetValueOrDefault(n.Form!) == script.Path) is not { } node)
            return null;
        ev.Target = node;
        // What the person sees of a chosen item is its text, not the value saved for it.
        if (node.Form!.Kind == XfaNodeKind.Field)
            ev.ShownText = XfaValues.ChoiceItems(node.Form).Where(i => i.Save == ev.NewText).Select(i => i.Display).FirstOrDefault(ev.NewText);
        return node;
    }

    private static XfaEventRun Gone(XfaEventScript script) =>
        XfaEventRun.Failed($"{script.Activity} on '{script.Path}': the object is no longer in the form.");

    /// <summary>What a failure calls the script.</summary>
    private static string Name(XfaEventScript script, ScriptNode node) =>
        $"{script.Activity} on '{(node.Name.Length > 0 ? node.Name : script.Path)}'";

    /// <summary>What the script that has just run did to the form, by path.</summary>
    /// <param name="paths">Where the form's parts were before it ran.</param>
    private static XfaEventRun Outcome(ScriptModel model, IReadOnlyDictionary<XfaFormNode, string> paths, XfaBudget budget)
    {
        var values = new List<XfaValueChange>();
        var state = new List<(string, string)>();
        var moved = new Dictionary<string, string?>(StringComparer.Ordinal);
        var now = paths;
        if (model.Rows.Count > 0)
        {
            now = XfaFormSom.Paths(model.Merged, budget);
            foreach (var (form, path) in paths)
            {
                if (now.GetValueOrDefault(form) is var place && place != path)
                    moved[path] = place;
            }
        }
        foreach (var (written, before) in model.Written)
        {
            var form = written.Form!;
            if (!now.TryGetValue(form, out var path) && model.Rows.Count > 0)
                continue;   // its row is gone
            if (string.IsNullOrEmpty(path))
                throw new FormCalcRuntimeException("it changes a part of the form that has no name.");
            if (!string.Equals(form.Value ?? "", before.Value ?? "", StringComparison.Ordinal))
                values.Add(new XfaValueChange(path, before.Value, form.Value));
            state.AddRange(XfaScriptState.Changes(path, before, form));
            // The row's own scripts run next, and must not take the value back.
            if (form.Kind is XfaNodeKind.Field or XfaNodeKind.ExclGroup && model.IsInAddedRow(written))
                state.Add((XfaScriptState.Filled(written.Parent is ScriptNode { Form: { Kind: XfaNodeKind.ExclGroup } group } ? now[group] : path), "1"));
        }
        return new XfaEventRun(values, state, null) { Records = model.Records(), Rows = [.. model.Rows], Moved = moved, Messages = [.. model.Messages], Notes = [.. model.Notes] };
    }

    // The form as a script sees it ---------------------------------------------------------------

    private sealed class Host(ScriptModel model, ScriptNode context, EventObject? ev = null) : IFcHost
    {
        public IFcObject Context => context;

        public bool Strict => ev != null;

        public System.Xml.Linq.XElement? PictureContext => context.Form?.Element;

        public object? ResolveRoot(string name) => name switch
        {
            "xfa" => model.Xfa,
            "$form" => model.FormRoot,
            "$event" when ev != null => ev,
            "$record" when model.RecordRoot != null => model.RecordRoot,
            "$record" when ev == null => null,
            // An event script changes answers for good, so it never carries on with a blank in place of a value.
            _ when ev != null => throw NotAvailable(name),
            _ => null,
        };
    }

    private sealed partial class ScriptModel
    {
        private readonly XfaReport _report;
        private EventObject? _event;
        private readonly XfaPageCount? _pageCount;

        /// <summary>What takes back all that the running script changed, run from last to first.</summary>
        private readonly List<Action> _undo = new();

        /// <summary>What <see cref="_undo"/> has a step for already.</summary>
        private readonly HashSet<object> _undoable = new();

        /// <summary>The parts of the form the running script changed, with what they were before it.</summary>
        private readonly OrderedDictionary<ScriptNode, XfaNodeState> _written = new();

        /// <summary>The same for the form's data beside its fields.</summary>
        private readonly OrderedDictionary<XElement, (string? TypeName, string Value)> _writtenRecords = new();

        private readonly List<string> _messages = new();
        private readonly HashSet<string> _notes = new(StringComparer.Ordinal);
        private readonly Dictionary<(ScriptNode, string), object?> _unshown = new();

        public ScriptModel(XfaFormNode root, XfaReport report, EventObject? ev, XfaPageCount? pageCount)
            : this(root, report, ev, pageCount, dataRoot: null)
        {
        }

        public ScriptModel(XfaFormNode root, XfaReport report, EventObject? ev = null, XfaPageCount? pageCount = null,
            XElement? dataRoot = null)
        {
            Merged = root;
            _report = report;
            _event = ev;
            _pageCount = pageCount;
            ForEvents = ev != null;
            RecordRoot = dataRoot == null ? null : new RecordNode(this, dataRoot, parent: null);
            var top = Wrap(root, parent: null, Nodes);
            // xfa -> form -> <root subform>: what SOM paths like xfa.form.form1.field expect.
            var form = new ScriptNode(this, null, "form", "form", parent: null);
            var xfa = new ScriptNode(this, null, "xfa", "xfa", parent: null);
            xfa.AddChild(form);
            form.SetParent(xfa);
            var above = form;
            if (root.Element.Name.LocalName == "pageArea" && root.Element.Ancestors().FirstOrDefault(e => e.Name.LocalName == "subform") is { } body)
            {
                // A header or footer: the form it belongs to has its name and its variables here, and nothing else.
                above = new ScriptNode(this, null, body.AttrOr("name", ""), "subform", form) { Body = body };
                form.AddChild(above);
            }
            above.AddChild(top);
            top.SetParent(above);
            FormRoot = form;
            Xfa = xfa;
            if (ev != null)
                xfa.AddChild(ev);
            if (pageCount != null)
                xfa.AddChild(new LayoutObject(pageCount));
        }

        /// <summary>An event script runs: a property excise does not have is an error, and an exclusion group has a value.</summary>
        public bool ForEvents { get; }

        /// <summary>What the running script has changed: each object once, with what it held before.</summary>
        public IReadOnlyDictionary<ScriptNode, XfaNodeState> Written => _written;

        /// <summary>The running script has changed something of the form.</summary>
        public bool HasChanged { get; private set; }

        /// <summary>The running script has written something, be it what was there already.</summary>
        public bool ChangedAnything { get; private set; }

        /// <summary>A script has changed the form's data beside its fields (<c>$record</c>).</summary>
        public bool RecordChanged { get; private set; }

        /// <summary>The messages the running script shows (#2754).</summary>
        public IReadOnlyList<string> Messages => _messages;

        /// <summary>What the running script did that the page does not show.</summary>
        public IReadOnlyCollection<string> Notes => _notes;

        public List<ScriptNode> Nodes { get; } = new();
        public ScriptNode FormRoot { get; }
        public ScriptNode Xfa { get; }
        public RecordNode? RecordRoot { get; }

        private ScriptNode Wrap(XfaFormNode node, ScriptNode? parent, List<ScriptNode> all)
        {
            var wrapper = new ScriptNode(this, node, node.Element.AttrOr("name", ""), ClassOf(node.Kind), parent);
            all.Add(wrapper);
            foreach (var child in node.Children)
                wrapper.AddChild(Wrap(child, wrapper, all));
            return wrapper;
        }

        private static string ClassOf(XfaNodeKind kind) => kind switch
        {
            XfaNodeKind.Subform => "subform",
            XfaNodeKind.Area => "area",
            XfaNodeKind.ExclGroup => "exclGroup",
            XfaNodeKind.Field => "field",
            _ => "draw",
        };

        public void BeginScript()
        {
            ForgetChanges();
            _messages.Clear();
            _notes.Clear();
        }

        /// <summary>Take back what the running script changed.</summary>
        public void AbortScript()
        {
            for (var i = _undo.Count - 1; i >= 0; i--)
                _undo[i]();
            ForgetChanges();
        }

        private void ForgetChanges()
        {
            _undo.Clear();
            _undoable.Clear();
            _written.Clear();
            _writtenRecords.Clear();
            ForgetRows();
            HasChanged = ChangedAnything = Recalculated = false;
        }

        /// <summary>
        /// Before a change that lasts beyond the running script: what makes it undone when the script fails. Only the first
        /// one for the same <paramref name="what"/> counts, because it goes back to before the script.
        /// </summary>
        private void Undoable(object what, Action takeBack)
        {
            if (_undoable.Add(what))
                _undo.Add(takeBack);
        }

        /// <summary>The fields and groups each data node is shown in, for event scripts: the two are one value.</summary>
        private Dictionary<XElement, List<ScriptNode>> ShownIn => field ??= Nodes.Where(n => n.Form!.BoundData != null)
            .GroupBy(n => n.Form!.BoundData!).ToDictionary(g => g.Key, g => g.ToList());

        /// <summary>The field that shows a data node, to use in its place; null when none does. Ends the script when that is no plain text field.</summary>
        public ScriptNode? ShownBy(XElement element, bool written)
        {
            if (!ForEvents || !ShownIn.TryGetValue(element, out var shown) || (!written && !shown.Exists(n => _written.ContainsKey(n)
                || n.Children.OfType<ScriptNode>().Any(_written.ContainsKey))))
                return null;
            return shown is [{ Form: { Kind: XfaNodeKind.Field } form } only] && XfaBindPicture.TryCreate(form.Element) == null && XfaFieldMap.UiKind(form.Element) is "textEdit" or "numericEdit" or "dateTimeEdit" or "choiceList" ? only
                : throw new FormCalcRuntimeException($"it uses the form's data '{element.Name.LocalName}', which a field shows in another way. Excise can't keep the two together.");
        }

        /// <summary>What the running script did to the data that no field shows, by place: the index at each level.</summary>
        public IReadOnlyList<XfaRecordChange> Records() => !ForEvents ? [] : [.. _writtenRecords
            .Where(w => w.Key.Value != w.Value.Value || w.Key.Attribute("typeName")?.Value != w.Value.TypeName).Select(w => w.Key)
            .Select(e => new XfaRecordChange([.. e.AncestorsAndSelf().TakeWhile(at => at != RecordRoot!.Element).Reverse().Select(at => at.ElementsBeforeSelf().Count())],
                e.Name.LocalName, e.Attribute("typeName")?.Value, e.HasElements ? null : e.Value))];

        public bool WriteRecord(XElement element, string? typeName, string? value)
        {
            if (value != null && ShownBy(element, written: true) is { } field)
                return field.SetValue(value);
            var currentType = element.Attribute("typeName")?.Value;
            var currentValue = element.Value;
            bool typeSame = typeName == null || string.Equals(currentType, typeName, StringComparison.Ordinal);
            bool valueSame = value == null || string.Equals(currentValue, value, StringComparison.Ordinal);
            if (typeSame && valueSame) return true;
            if (_writtenRecords.TryAdd(element, (currentType, currentValue)))
            {
                Undoable(element, () =>
                {
                    element.SetAttributeValue("typeName", currentType);
                    if (!element.HasElements && element.Value != currentValue) element.Value = currentValue;
                });
            }
            RecordChanged = true;
            _countedWrites++;
            if (typeName != null) element.SetAttributeValue("typeName", typeName);
            if (value != null) element.Value = value;
            HasChanged = true;
            return true;
        }

        public bool Write(ScriptNode node, string? value)
        {
            ChangedAnything = true;
            var form = node.Form;
            if (form is not { Kind: XfaNodeKind.Field } && !(ForEvents && form is { Kind: XfaNodeKind.ExclGroup })) return false;
            // A group is cleared by switching off the member that is on.
            if (form.Kind == XfaNodeKind.ExclGroup && string.IsNullOrEmpty(value))
            {
                foreach (var member in node.Children.OfType<ScriptNode>().Where(m => m.Form is { Kind: XfaNodeKind.Field } field && XfaValues.IsOn(field)))
                    Write(member, XfaValues.OffValue(member.Form!));
                value = null;
            }
            if (string.Equals(form.Value, value, StringComparison.Ordinal) && form.RichValue == null) return true;
            Remember(node, form);
            form.Value = value;
            form.RichValue = null;
            form.ValueSetOnOpen |= !ForEvents;
            HasChanged = true;
            _report.ScriptWrote(node.Name);
            return true;
        }

        /// <summary>Set a property to a value it can have.</summary>
        public bool Set(ScriptNode node, XfaScriptProperty property, string value)
        {
            ChangedAnything = true;
            var form = node.Form!;
            if ((property.TemplateCounts ? property.Of(form) : form.Scripted[property]) == value)
                return true;
            Remember(node, form);
            form.Scripted = form.Scripted.With(property, value);
            HasChanged = true;
            return true;
        }

        private void Remember(ScriptNode node, XfaFormNode form)
        {
            // What it held before the script, however often the script writes it.
            var (before, setOnOpen) = (XfaNodeState.Of(form), form.ValueSetOnOpen);
            if (!_written.TryAdd(node, before))
                return;
            Undoable(node, () =>
            {
                before.PutBack(form);
                form.ValueSetOnOpen = setOnOpen;
            });
        }
    }

    private sealed partial class ScriptNode : IFcObject
    {
        private readonly ScriptModel _model;
        private readonly List<IFcObject> _children = new();

        public ScriptNode(ScriptModel model, XfaFormNode? form, string name, string className, ScriptNode? parent)
        {
            _model = model;
            Form = form;
            Name = name;
            ClassName = className;
            Parent = parent;
        }

        public XfaFormNode? Form { get; }
        public string Name { get; }
        public string ClassName { get; }
        public IFcObject? Parent { get; private set; }
        public IReadOnlyList<IFcObject> Children => _children;

        public bool TryStart(string activity)
        {
            if (Form == null) return false;
            _model.StartFromFormula(this, activity);
            return true;
        }

        public void AddChild(IFcObject child) => _children.Add(child);
        public void InsertChild(int at, ScriptNode child) => _children.Insert(at, child);
        public void RemoveChildAt(int at) => _children.RemoveAt(at);
        public void SetParent(ScriptNode parent) => Parent = parent;

        public bool TryGetProperty(string name, out object? value)
        {
            value = null;
            switch (name)
            {
                case "rawValue":
                    if (_model.ForEvents && Form is { Kind: XfaNodeKind.ExclGroup })
                    {
                        value = GroupValue(Form);
                        return true;
                    }
                    if (Form is not { Kind: XfaNodeKind.Field or XfaNodeKind.Draw }) return false;
                    value = Form.Value;
                    return true;
                case "name": value = Name; return true;
                case "className": value = ClassName; return true;
                default:
                    if (Form != null && Formula(name) is { } found)
                    {
                        value = found;
                        return true;
                    }
                    if (_model.ForEvents && (Form == null || UnsupportedProperties.Contains(name)))
                        throw NotAvailable(name);
                    return false;
            }
        }

        public bool TrySetProperty(string name, object? value) => name switch
        {
            "rawValue" => _model.Write(this, value switch
            {
                null => null,
                double d => FormCalcValue.NumberToText(d),
                string s => s,
                _ => null,
            }),
            _ => SetFormula(name, value),
        };

        /// <summary>What a formula finds at a name of <see cref="XfaScriptProperty"/>: its value, a step on the way to it, or null.</summary>
        public object? Formula(string path) =>
            XfaScriptProperty.InFormula(path, Form!.Kind, _model.ForEvents) is { } property ? property.Of(Form)
                : XfaScriptProperty.IsFormulaStep(path, Form.Kind, _model.ForEvents) ? new FormulaStep(this, path) : null;

        public bool SetFormula(string path, object? value) => Form != null
            && XfaScriptProperty.InFormula(path, Form.Kind, _model.ForEvents) is { } property
            && Set(property, FormCalcValue.ToText(value));

        private bool Set(XfaScriptProperty property, string value) =>
            property.IsValid(value) && property.CanSet(Form!.Element) && _model.Set(this, property, value);
    }

    /// <summary>
    /// A step on the way to a property of an object, as <c>font.fill</c> is to <c>font.fill.color.value</c> (#2633).
    /// Nothing else beside the way can be read or changed.
    /// </summary>
    private sealed class FormulaStep(ScriptNode owner, string path) : IFcObject
    {
        public string Name => path[(path.LastIndexOf('.') + 1)..];
        public string ClassName => Name;
        public IFcObject? Parent => null;
        public IReadOnlyList<IFcObject> Children => [];

        public bool TryGetProperty(string name, out object? value) => (value = owner.Formula($"{path}.{name}")) != null;

        public bool TrySetProperty(string name, object? value) => owner.SetFormula($"{path}.{name}", value);
    }

    /// <summary><c>xfa.layout</c>: how many pages the form takes (#2633), and nothing else about the layout.</summary>
    private sealed class LayoutObject(XfaPageCount pageCount) : IFcObject
    {
        public string Name => "layout";
        public string ClassName => "layoutPseudoModel";
        public IFcObject? Parent => null;
        public IReadOnlyList<IFcObject> Children => [];

        public bool TryGetProperty(string name, out object? value)
        {
            value = null;
            return false;
        }

        public bool TrySetProperty(string name, object? value) => false;

        public bool TryAsk(string method, out object? answer)
        {
            answer = method == "pageCount" ? (double)pageCount.Ask() : null;
            return answer != null;
        }
    }

    /// <summary>A script that ran for the whole entry asked for the letter typed.</summary>
    private sealed class TypingWantedException : Exception;

    /// <summary><c>$event</c>: the text the person entered and what was there before. Read-only.</summary>
    private sealed class EventObject(string newText, string prevText) : IFcObject
    {
        public string NewText { get; } = newText;
        public string PrevText { get; } = prevText;

        /// <summary>The new text as the person sees it (#2754).</summary>
        public string ShownText { get; set; } = newText;

        /// <summary>It is a <c>change</c> event, which comes before the field is left.</summary>
        public bool IsChange { get; init; }

        /// <summary>Another script started this one (<c>execEvent</c>), so nothing was entered.</summary>
        public bool IsStarted { get; init; }

        /// <summary>The entry was typed, so a script can ask for it letter by letter (#2878).</summary>
        public bool CanType { get; init; }

        /// <summary>The keystroke the script runs for; null while it runs for the whole entry.</summary>
        public XfaTyping? Typing { get; set; }

        /// <summary>The keystroke, or the end of this run when the script has to run for each. Null when nothing was typed.</summary>
        public XfaTyping? Key => Typing ?? (CanType ? throw new TypingWantedException() : null);

        /// <summary>The object whose event it is.</summary>
        public ScriptNode? Target { get; set; }

        public string Name => "event";
        public string ClassName => "eventPseudoModel";
        public IFcObject? Parent => null;
        public IReadOnlyList<IFcObject> Children => [];

        public bool TryGetProperty(string name, out object? value)
        {
            value = name switch
            {
                "newText" when !IsStarted => NewText,
                "prevText" when !IsStarted => PrevText,
                "name" => Name,
                _ => throw NotAvailable("event." + name),
            };
            return true;
        }

        public bool TrySetProperty(string name, object? value) => false;
    }

    /// <summary>
    /// The form's data as a calculation sees <c>$record</c> (#2633). A script may read a node's value and
    /// <c>typeName</c>, and may write those two; nothing here reaches outside the form.
    /// </summary>
    private sealed partial class RecordNode : IFcObject
    {
        private readonly ScriptModel _model;
        private readonly XElement _element;
        private readonly List<IFcObject> _children;

        public RecordNode(ScriptModel model, XElement element, RecordNode? parent)
        {
            _model = model;
            _element = element;
            Parent = parent;
            _children = element.Elements().Select(child => (IFcObject)new RecordNode(model, child, this)).ToList();
        }

        public XElement Element => _element;

        public string Name => _element.Name.LocalName;
        public string ClassName => "dataValue";
        public IFcObject? Parent { get; }
        public IReadOnlyList<IFcObject> Children => _children;

        public bool TryGetProperty(string name, out object? value)
        {
            switch (name)
            {
                case "typeName":
                    value = _element.Attribute("typeName")?.Value ?? "";
                    return true;
                case "rawValue" or "value":
                    value = _element.HasElements ? "" : _model.ShownBy(_element, written: false) is { } field ? field.Form!.Value ?? "" : _element.Value;
                    return true;
                case "name":
                    value = Name;
                    return true;
                default:
                    value = null;
                    return false;
            }
        }

        public bool TrySetProperty(string name, object? value) => name switch
        {
            "typeName" => _model.WriteRecord(_element, FormCalcValue.ToText(value), null),
            "rawValue" or "value" => !_element.HasElements && _model.WriteRecord(_element, null, FormCalcValue.ToText(value)),
            _ => false,
        };
    }
}

/// <summary>A script of the form and the language it is in: JavaScript, else FormCalc.</summary>
internal readonly record struct XfaScriptSource(string Text, bool JavaScript);

/// <summary>
/// How many pages the form takes, for a calculation that asks (#2633). Calculations run before the layout, so
/// this is the count of the layout before; when that was wrong, the form is calculated and laid out again.
/// </summary>
internal sealed class XfaPageCount(int pages)
{
    /// <summary>A script has asked.</summary>
    public bool Asked { get; private set; }

    public int Ask()
    {
        Asked = true;
        return pages;
    }
}
