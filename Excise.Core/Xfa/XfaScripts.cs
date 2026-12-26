using System.Xml.Linq;
using Excise.Core.Xfa.FormCalc;

namespace Excise.Core.Xfa;

/// <summary>
/// Runs a dynamic form's FormCalc <c>initialize</c> and <c>calculate</c> scripts against the merged form,
/// before layout (#1570). Called from the layout pipeline of <see cref="PdfXfaLayout"/> only: at open
/// (<see cref="PdfXfaLayout.ApplyXfaLayout"/>, which the GUI and <c>fill-form</c> call) and when a filled
/// form is laid out again (<c>PdfXfaLayout.Relayout</c>, #2029). Redaction, save, print-copy creation and
/// every other command never run a script.
/// </summary>
/// <remarks>
/// A script can write a field's value, any object's presence, the color of a field's or
/// label's text, and labels on the form's data (<c>$record</c> values and <c>typeName</c>, #2633).
/// Each script
/// is a transaction: if it fails, whatever it wrote is undone and it is reported, and the rest carry on.
/// JavaScript is never run. A field's own change, click, exit and validate scripts run after a person fills
/// it (#2690, <see cref="XfaEventScripts"/>); no other event runs.
/// </remarks>
internal static class XfaScripts
{
    /// <summary>Calculate passes before giving up on a form whose values keep changing.</summary>
    internal const int MaxCalculatePasses = 10;

    /// <summary>Scripts run for one form, in total.</summary>
    internal const int MaxScriptRuns = 20_000;

    /// <summary>Wall-clock time for all scripts of one form.</summary>
    internal static readonly TimeSpan TotalTimeLimit = TimeSpan.FromSeconds(5);

    /// <param name="presence">What event scripts showed or hid (<see cref="ApplyPresence"/>); a calculation may still change it.</param>
    /// <param name="pageCount">What <c>xfa.layout.pageCount()</c> answers; without it a script cannot ask.</param>
    /// <param name="dataRoot">The datasets root a calculation may label through <c>$record</c> (#2633).</param>
    public static void Run(XfaFormNode root, XfaBudget budget, XfaReport report, CancellationToken cancellation,
        IReadOnlyDictionary<string, string>? presence = null, XfaPageCount? pageCount = null, XElement? dataRoot = null)
    {
        var model = new ScriptModel(root, report, pageCount: pageCount, dataRoot: dataRoot);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var runs = 0;

        void CheckDeadline()
        {
            budget.CheckTimeAndCancellation();
            if (clock.Elapsed > TotalTimeLimit)
                throw new FormCalcRuntimeException("The form's scripts exceeded their shared time limit.");
        }

        bool CanRun()
        {
            budget.Tick();
            if (runs >= MaxScriptRuns) { report.Note($"FormCalc: stopped after {MaxScriptRuns} scripts"); return false; }
            if (clock.Elapsed > TotalTimeLimit) { report.Note("FormCalc: stopped at the time limit"); return false; }
            return true;
        }

        // 1. initialize, in document order.
        foreach (var node in model.Nodes)
        {
            foreach (var ev in node.Form!.Element.ChildrenNamed("event"))
            {
                if (ev.AttrOr("activity", "") != "initialize" || FormCalcSource(ev.Child("script")) is not { } source)
                    continue;
                if (!CanRun()) return;
                runs++;
                RunOne(model, node, source, "initialize", cancellation, report, CheckDeadline, store: false, out _);
            }
        }

        if (presence != null)
            ApplyPresence(root, presence, budget);

        // 2. calculate, until the values settle. A script that failed is not run again.
        var failed = new HashSet<ScriptNode>();
        for (var pass = 1; pass <= MaxCalculatePasses; pass++)
        {
            var changed = false;
            foreach (var node in model.Nodes)
            {
                var calc = node.Form!.Element.Child("calculate");
                if (calc == null || failed.Contains(node) || calc.AttrOr("override", "error") == "disabled"
                    || FormCalcSource(calc.Child("script")) is not { } source)
                    continue;
                if (!CanRun()) return;
                runs++;
                if (RunOne(model, node, source, "calculate", cancellation, report, CheckDeadline, store: node.Form!.Kind == XfaNodeKind.Field, out var ok))
                    changed = true;
                if (!ok) failed.Add(node);
            }
            if (!changed) return;
            if (pass == MaxCalculatePasses)
                report.Note($"FormCalc: calculations were still changing after {MaxCalculatePasses} passes");
        }
    }

    /// <summary>Show or hide the objects <paramref name="presence"/> names by SOM path; one that is not in the form is passed over.</summary>
    public static void ApplyPresence(XfaFormNode root, IReadOnlyDictionary<string, string> presence, XfaBudget budget)
    {
        if (presence.Count == 0)
            return;
        foreach (var (node, path) in XfaFormSom.Paths(root, budget))
        {
            if (presence.TryGetValue(path, out var value))
                node.PresenceOverride = value;
        }
    }

    /// <summary>The script text when it is FormCalc (the default language), else null.</summary>
    private static string? FormCalcSource(XElement? script)
    {
        if (script == null) return null;
        var type = script.AttrOr("contentType", "application/x-formcalc");
        if (!type.Contains("formcalc", StringComparison.OrdinalIgnoreCase)) return null;
        var text = script.Value;
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>Run one script; true when it changed the form. Failure undoes the script's writes.</summary>
    private static bool RunOne(ScriptModel model, ScriptNode node, string source, string activity,
        CancellationToken cancellation, XfaReport report, Action checkDeadline, bool store, out bool ok)
    {
        ok = true;
        model.BeginScript();
        try
        {
            var host = new Host(model, node);
            var result = FormCalcInterpreter.Evaluate(source, host, new FcLimits(), cancellation, checkDeadline);
            if (store && FormCalcValue.Scalar(result) is { } scalar)
            {
                var text = scalar is double d ? FormCalcValue.NumberToText(d) : (string)scalar;
                model.Write(node, text);
            }
            var changed = model.EndScript();
            report.ScriptRan(activity);
            return changed;
        }
        catch (Exception ex) when (ex is FormCalcSyntaxException or FormCalcRuntimeException)
        {
            model.AbortScript();
            ok = false;
            report.ScriptFailed($"{activity} on '{node.Name}': {ex.Message}");
            return false;
        }
        catch (Exception ex) when (ex is OperationCanceledException or XfaLayoutException)
        {
            model.AbortScript();
            throw;
        }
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

    /// <summary>The script text when it is FormCalc and meant to run here, not on a server.</summary>
    internal static string? ClientSource(XElement? script) =>
        script?.AttrOr("runAt", "client") == "server" ? null : FormCalcSource(script);

    /// <summary>An exclusion group's value: the on value of the member that is on, blank when none is.</summary>
    private static string? GroupValue(XfaFormNode group) =>
        group.Value ?? group.Children.FirstOrDefault(m => m.Kind == XfaNodeKind.Field
            && m.Value is { Length: > 0 } value && value == XfaValues.OnValue(m))?.Value;

    /// <summary>
    /// Run one event script on <paramref name="root"/>, a merged form with its calculations done. When it
    /// fails the form is as it was; else the form holds what it wrote, which the result lists.
    /// </summary>
    public static XfaEventRun RunEvent(XfaFormNode root, XfaEventScript script, string? newText, string? oldText,
        XfaBudget budget, CancellationToken cancellation)
    {
        var failed = RunOnce(root, script, newText, oldText, budget, cancellation, keep: true, out var run, out _);
        return failed == null ? run! : XfaEventRun.Failed(failed);
    }

    /// <summary>
    /// Ask a <c>validate</c> script whether the form's value is good. Whatever it writes is undone. A script
    /// that gives no answer does not object. <paramref name="failure"/> says why a script did not finish.
    /// </summary>
    public static bool RunCheck(XfaFormNode root, XfaEventScript script, string? text, XfaBudget budget,
        CancellationToken cancellation, out string? failure)
    {
        failure = RunOnce(root, script, text, text, budget, cancellation, keep: false, out _, out var answer);
        return failure != null || answer == null || FormCalcValue.IsTrue(answer);
    }

    /// <returns>Why the script failed; null when it ran to the end.</returns>
    private static string? RunOnce(XfaFormNode root, XfaEventScript script, string? newText, string? oldText,
        XfaBudget budget, CancellationToken cancellation, bool keep, out XfaEventRun? run, out object? answer)
    {
        run = null;
        answer = null;
        var paths = XfaFormSom.Paths(root, budget);
        var ev = new EventObject(newText ?? "", oldText ?? "");
        var model = new ScriptModel(root, new XfaReport(), ev);
        if (model.Nodes.FirstOrDefault(n => paths.GetValueOrDefault(n.Form!) == script.Path) is not { } node)
            return $"{script.Activity} on '{script.Path}': the object is no longer in the form.";

        var what = $"{script.Activity} on '{(node.Name.Length > 0 ? node.Name : script.Path)}'";
        model.BeginScript();
        try
        {
            answer = FormCalcValue.Scalar(FormCalcInterpreter.Evaluate(
                script.Source, new Host(model, node, ev), new FcLimits(), cancellation, budget.CheckTimeAndCancellation));
            var values = new List<XfaValueChange>();
            var presence = new List<(string, string)>();
            foreach (var (written, value, shown) in model.Written)
            {
                var form = written.Form!;
                if (!paths.TryGetValue(form, out var path) || path.Length == 0)
                    throw new FormCalcRuntimeException("it changes a part of the form that has no name.");
                if (!string.Equals(form.Value ?? "", value ?? "", StringComparison.Ordinal))
                    values.Add(new XfaValueChange(path, value, form.Value));
                if (form.PresenceOverride is { } now && now != shown)
                    presence.Add((path, now));
            }
            run = new XfaEventRun(values, presence, null);
            if (keep)
                model.EndScript();
            else
                model.AbortScript();
            return null;
        }
        catch (Exception ex) when (ex is FormCalcSyntaxException or FormCalcRuntimeException)
        {
            model.AbortScript();
            return $"{what}: {ex.Message}";
        }
        catch (Exception ex) when (ex is OperationCanceledException or XfaLayoutException)
        {
            model.AbortScript();
            throw;
        }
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
            "$record" when ev == null => model.RecordRoot,
            // An event script changes answers for good, so it never carries on with a blank in place of a value.
            _ when ev != null => throw NotAvailable(name),
            _ => null,
        };
    }

    private sealed class ScriptModel
    {
        private readonly XfaReport _report;
        private readonly List<(ScriptNode Node, string? Value, XElement? Rich, string? Presence, string? Color)> _undo = new();
        private readonly List<(XElement Element, string? TypeName, string Value)> _recordUndo = new();
        private bool _changed;

        public ScriptModel(XfaFormNode root, XfaReport report, EventObject? ev, XfaPageCount? pageCount)
            : this(root, report, ev, pageCount, dataRoot: null)
        {
        }

        public ScriptModel(XfaFormNode root, XfaReport report, EventObject? ev = null, XfaPageCount? pageCount = null,
            XElement? dataRoot = null)
        {
            _report = report;
            ForEvents = ev != null;
            RecordRoot = dataRoot == null ? null : new RecordNode(this, dataRoot, parent: null);
            var top = Wrap(root, parent: null, Nodes);
            // xfa -> form -> <root subform>: what SOM paths like xfa.form.form1.field expect.
            var form = new ScriptNode(this, null, "form", "form", parent: null);
            var xfa = new ScriptNode(this, null, "xfa", "xfa", parent: null);
            xfa.AddChild(form);
            form.SetParent(xfa);
            form.AddChild(top);
            top.SetParent(form);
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
        public IEnumerable<(ScriptNode Node, string? Value, string? Presence)> Written =>
            _undo.DistinctBy(u => u.Node).Select(u => (u.Node, u.Value, u.Presence));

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

        public void BeginScript() { _undo.Clear(); _recordUndo.Clear(); _changed = false; }

        public bool EndScript() => _changed;

        public void AbortScript()
        {
            for (var i = _undo.Count - 1; i >= 0; i--)
            {
                var (node, value, rich, presence, color) = _undo[i];
                node.Form!.Value = value;
                node.Form.RichValue = rich;
                node.Form.PresenceOverride = presence;
                node.Form.TextColorOverride = color;
            }
            for (var i = _recordUndo.Count - 1; i >= 0; i--)
            {
                var (element, typeName, value) = _recordUndo[i];
                if (typeName == null) element.SetAttributeValue("typeName", null);
                else element.SetAttributeValue("typeName", typeName);
                element.Value = value;
            }
            _undo.Clear();
            _recordUndo.Clear();
            _changed = false;
        }

        public bool WriteRecord(XElement element, string? typeName, string? value)
        {
            var currentType = element.Attribute("typeName")?.Value;
            var currentValue = element.Value;
            bool typeSame = typeName == null || string.Equals(currentType, typeName, StringComparison.Ordinal);
            bool valueSame = value == null || string.Equals(currentValue, value, StringComparison.Ordinal);
            if (typeSame && valueSame) return true;
            if (_recordUndo.TrueForAll(u => u.Element != element))
                _recordUndo.Add((element, currentType, currentValue));
            if (typeName != null) element.SetAttributeValue("typeName", typeName);
            if (value != null) element.Value = value;
            _changed = true;
            return true;
        }

        public bool Write(ScriptNode node, string? value)
        {
            var form = node.Form;
            if (form is not { Kind: XfaNodeKind.Field } && !(ForEvents && form is { Kind: XfaNodeKind.ExclGroup })) return false;
            if (string.Equals(form.Value, value, StringComparison.Ordinal) && form.RichValue == null) return true;
            Remember(node, form);
            form.Value = value;
            form.RichValue = null;
            _changed = true;
            _report.ScriptWrote(node.Name);
            return true;
        }

        public bool WritePresence(ScriptNode node, string presence)
        {
            var form = node.Form;
            if (form == null || presence is not ("visible" or "hidden" or "invisible" or "inactive")) return false;
            if (form.Presence == presence) return true;
            Remember(node, form);
            form.PresenceOverride = presence;
            _changed = true;
            return true;
        }

        public bool WriteTextColor(ScriptNode node, string color)
        {
            if (node.Form is not { } form || !XfaColor.TryParse(color, out _)) return false;
            if (form.TextColorOverride == color) return true;
            Remember(node, form);
            form.TextColorOverride = color;
            _changed = true;
            return true;
        }

        private void Remember(ScriptNode node, XfaFormNode form)
            => _undo.Add((node, form.Value, form.RichValue, form.PresenceOverride, form.TextColorOverride));
    }

    private sealed class ScriptNode : IFcObject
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

        public void AddChild(IFcObject child) => _children.Add(child);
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
                case "presence":
                    if (Form == null) return false;
                    value = Form.Presence;
                    return true;
                // The color of the text only: an event script's writes are stored, and a color has nowhere to be.
                case "font" when !_model.ForEvents && Form is { Kind: XfaNodeKind.Field or XfaNodeKind.Draw }:
                    value = new TextColor(this, "font");
                    return true;
                case "fontColor" when !_model.ForEvents && Form is { Kind: XfaNodeKind.Field or XfaNodeKind.Draw }:
                    value = Color;
                    return true;
                case "name": value = Name; return true;
                case "className": value = ClassName; return true;
                default:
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
            "presence" => _model.WritePresence(this, FormCalcValue.ToText(value)),
            "fontColor" when !_model.ForEvents && Form is { Kind: XfaNodeKind.Field or XfaNodeKind.Draw } => SetColor(value),
            _ => false,
        };

        public string Color => Form?.TextColorOverride
            ?? Form?.Element.Child("font")?.Child("fill")?.Child("color")?.Attr("value") ?? "0,0,0";

        public bool SetColor(object? value) => _model.WriteTextColor(this, FormCalcValue.ToText(value));
    }

    /// <summary>
    /// The way to an object's text color, <c>font.fill.color.value</c> (#2633), one object for each step. Nothing
    /// else about the font can be read or changed.
    /// </summary>
    private sealed class TextColor(ScriptNode owner, string step) : IFcObject
    {
        public string Name => step;
        public string ClassName => step;
        public IFcObject? Parent => null;
        public IReadOnlyList<IFcObject> Children => [];

        public bool TryGetProperty(string name, out object? value)
        {
            value = (step, name) switch
            {
                ("font", "fill") or ("fill", "color") => new TextColor(owner, name),
                ("color", "value") => owner.Color,
                _ => null,
            };
            return value != null;
        }

        public bool TrySetProperty(string name, object? value) => (step, name) == ("color", "value") && owner.SetColor(value);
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

    /// <summary><c>$event</c>: the text the person entered and what was there before. Read-only.</summary>
    private sealed class EventObject(string newText, string prevText) : IFcObject
    {
        public string Name => "event";
        public string ClassName => "eventPseudoModel";
        public IFcObject? Parent => null;
        public IReadOnlyList<IFcObject> Children => [];

        public bool TryGetProperty(string name, out object? value)
        {
            value = name switch
            {
                "newText" => newText,
                "prevText" => prevText,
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
    private sealed class RecordNode : IFcObject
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
                    value = _element.HasElements ? "" : _element.Value;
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
