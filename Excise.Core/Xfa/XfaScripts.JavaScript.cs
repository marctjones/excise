using System.Globalization;
using System.Xml.Linq;
using Excise.Core.Xfa.FormCalc;
using Excise.XfaJavaScript;

namespace Excise.Core.Xfa;

/// <summary>
/// #2754: the form as a JavaScript script sees it. What is here is all a script can reach: the form's own
/// objects, the entry that set the script off, the page count, and messages to the person. Nothing leads to a
/// file, the network, a link, the printer or the rest of the document.
/// </summary>
/// <remarks>
/// A name excise knows nothing of ends the script (<see cref="NotAvailable"/>), and the script is undone and
/// reported. Answering <c>undefined</c> would send it down a wrong branch without a word.
/// </remarks>
internal static partial class XfaScripts
{
    /// <summary>Longest message of a form shown to the person, in characters.</summary>
    private const int MaxMessageLength = 500;

    /// <summary>
    /// Run one script. Its result is a value as <see cref="IJsObject"/> describes, null for none. Throws
    /// <see cref="FormCalcRuntimeException"/> when it did not finish; the caller undoes what it wrote.
    /// </summary>
    private static object? RunJavaScript(ScriptModel model, ScriptNode node, string source, XfaScriptClock scripts) =>
        RunJavaScript(model, model.Libraries.Program(source), new JavaScriptHost(model, node), scripts);

    private static object? RunJavaScript(ScriptModel model, JsProgram program, IJsHost host, XfaScriptClock scripts)
    {
        var outcome = JsEngine.Run(program, host, LimitsFor(scripts), scripts.Stop);
        scripts.Stop.ThrowIfCancellationRequested();
        model.CheckDeadline();
        return outcome.Status switch
        {
            JsStatus.Completed => outcome.Value is JsUndefined ? null : outcome.Value,
            JsStatus.Refused when outcome.Reason!.StartsWith("syntax:", StringComparison.Ordinal) =>
                throw new FormCalcRuntimeException($"excise can't read its JavaScript ({outcome.Reason["syntax:".Length..].Trim()})."),
            JsStatus.Refused => throw new FormCalcRuntimeException($"it uses JavaScript excise doesn't run ({outcome.Reason})."),
            _ => throw new FormCalcRuntimeException(outcome.Limit switch
            {
                JsLimit.Repeats => $"it was stopped: {outcome.Reason}.",
                JsLimit.Rounds => $"it was stopped after too many rounds: {outcome.Reason}.",
                JsLimit.Memory => $"it was stopped for using too much memory ({outcome.Reason}).",
                JsLimit.Time => $"it was stopped for taking too long ({outcome.Reason}).",
                _ => $"its JavaScript stopped ({outcome.Reason}).",
            }),
        };
    }

    private static JsLimits LimitsFor(XfaScriptClock scripts)
    {
        var limits = new JsLimits();
        return scripts.Remaining < limits.TimeLimit ? new JsLimits { TimeLimit = scripts.Remaining } : limits;
    }

    private sealed class JavaScriptHost(ScriptModel model, ScriptNode context) : IJsHost
    {
        public object? This
        {
            get
            {
                model.Running = context;
                return context;
            }
        }

        public bool TryGetGlobal(string name, out object? value) => TryGet(context, name, out value);

        public bool TryGetGlobal(string name, JsLibrary library, out object? value) => TryGet(model.OwnerOf(library), name, out value);

        public object CaptureState() => model.CaptureState();

        public bool IsInState(object state) => model.IsInState((ScriptModel.Moment)state);

        /// <param name="from">Where a plain name is looked for: the script's object, or the one a library belongs to.
        /// <c>$</c> and <c>resolveNode</c> mean the script's own object in both, as forms that pass "this" on rely on.</param>
        private bool TryGet(ScriptNode from, string name, out object? value)
        {
            value = name switch
            {
                "xfa" => model.JsXfa,
                "app" => model.JsApp,
                "event" => throw NotAvailable(name),
                "$" => context,
                _ when name.StartsWith('$') => model.Root(name),
                "resolveNode" or "resolveNodes" => new JsPart(name, call: (_, args) => model.ResolveCall(context, name, args)),
                _ => model.Search(from, name) ?? (name == "parent" ? context.Parent : null),
            };
            return value != null;
        }
    }

    /// <summary>The objects JavaScript reaches by name, made once so that a script can compare them.</summary>
    private sealed partial class ScriptModel
    {
        private readonly Dictionary<(ScriptNode, string), string> _places = new();
        private readonly Dictionary<JsLibrary, ScriptNode> _owners = new();
        private readonly Dictionary<JsLibrary, object?> _libraryUndo = new();
        /// <summary>What <see cref="Named"/> found. Emptied when a script adds or removes a row.</summary>
        private readonly Dictionary<(ScriptNode, string), IReadOnlyList<ScriptNode>> _named = new();
        private int _recordWrites;
        private int _visits;

        /// <summary>The pages the form takes as it is shown; null when that is not known.</summary>
        public int? ShownPages { get; init; }

        /// <summary>For a script that asks the person something; null where it can't.</summary>
        public XfaQuestions? Questions { get; init; }

        /// <summary>
        /// The running script asked for the calculations. They run when it is done, so until then it can't read what they work out.
        /// </summary>
        public bool Recalculated { get; private set; }

        public object Recalculate()
        {
            Recalculated = true;
            return JsUndefined.Value;
        }

        /// <summary>The names the form's scripts keep values under.</summary>
        public IReadOnlySet<string> OwnNames => Libraries.OwnNames(Merged.Element.AncestorsAndSelf().Last());

        /// <summary>
        /// Run the scripts another object has for an event (#2633), as <c>execEvent</c> does: inside the script that
        /// asks, so its limits, and its undo, hold for both. An event without a script does nothing.
        /// </summary>
        public object Start(ScriptNode node, string activity, bool fromFormula = false)
        {
            var element = node.Form!.Element;
            var holders = (activity is "calculate" or "validate" ? element.ChildrenNamed(activity)
                : element.ChildrenNamed("event").Where(e => e.AttrOr("activity", "") == activity && e.AttrOr("ref", "$") is "" or "$")).ToList();
            if (holders.Exists(h => h.Child("submit") != null || h.Child("execute") != null || h.Child("signData") != null))
                throw new FormCalcRuntimeException($"it starts {activity} on '{node.Name}', which sends the form or goes online. Excise never does.");
            holders.RemoveAll(h => string.IsNullOrWhiteSpace(h.Child("script")?.Value));
            if (holders.Count == 0)
                return JsUndefined.Value;
            var what = $"{activity} on '{node.Name}'";
            if (holders.Count > 1 || ClientSource(holders[0].Child("script")) is not { } source)
                throw new FormCalcRuntimeException($"it starts {what}, which excise doesn't run.");

            // JavaScript in a formula that JavaScript started would not see what the first left in the form's variables.
            if (source.JavaScript && _formulaInScript)
                throw new FormCalcRuntimeException($"it starts {what} from a formula that JavaScript started, which excise doesn't do.");
            if (++_started > new JsLimits().MaxScriptDepth)
                throw new FormCalcRuntimeException($"the form's scripts start each other without end, the last one {what}.");

            var (outer, running, inScript) = (_event, Running, _formulaInScript);
            if (outer != null)
                _event = new EventObject("", "") { Target = node, IsStarted = true };
            if (source.JavaScript)
                return new JsScriptCall(Libraries.Program(source.Text), new JavaScriptHost(this, node), what, Finished, Left);
            try
            {
                _formulaInScript = !fromFormula;
                CheckDeadline();
                Finished(EvaluateFormula(source.Text, new Host(this, node, _event), Clock.Stop, CheckDeadline) switch
                {
                    double d => FormCalcValue.NumberToText(d),
                    var text => text,
                });
                return JsUndefined.Value;
            }
            catch (FormCalcSyntaxException ex)
            {
                throw new FormCalcRuntimeException($"{what}: {ex.Message}");
            }
            catch (FormCalcRuntimeException ex)
            {
                throw new FormCalcRuntimeException($"{what}: {ex.Message}");
            }
            finally
            {
                Left();
            }

            void Finished(object? value)
            {
                if (activity == "calculate" && value is not (null or JsUndefined) && node.Form.Kind == XfaNodeKind.Field && !node.SetValue(value))
                    throw new FormCalcRuntimeException($"what {what} works out is not a value the field can hold.");
            }

            void Left()
            {
                (_event, Running, _formulaInScript) = (outer, running, inScript);
                _started--;
            }
        }

        private int _started;
        private bool _formulaInScript;

        /// <summary><see cref="Start"/> for a formula, which runs any JavaScript on its own.</summary>
        public void StartFromFormula(ScriptNode node, string activity)
        {
            if (Start(node, activity, fromFormula: true) is not JsScriptCall call)
                return;
            try
            {
                call.Finished!(RunJavaScript(this, call.Program, call.Host, Clock));
            }
            catch (FormCalcRuntimeException ex)
            {
                throw new FormCalcRuntimeException($"{call.What}: {ex.Message}");
            }
            finally
            {
                call.Left!();
            }
        }

        /// <summary>The time all scripts share, for those that others start.</summary>
        public required XfaScriptClock Clock { get; init; }

        /// <summary>The form's own functions and variables (#2878).</summary>
        public required XfaLibraries Libraries { get; set; }

        /// <summary>All that the running script can have changed, at one moment.</summary>
        public sealed record Moment(Dictionary<ScriptNode, XfaNodeState> Written, Dictionary<(ScriptNode, string), object?> Unshown,
            int RecordWrites, int OtherWrites, int Messages, int Notes, (string?, int?, int?) Key);

        public Moment CaptureState() => new(
            _undo.ToDictionary(u => u.Node, u => XfaNodeState.Of(u.Node.Form!)), new(_unshown), _recordWrites, _rowUndo.Count + _variableWrites, _messages.Count, _notes.Count, KeyNow);

        private (string?, int?, int?) KeyNow => (_event?.Typing?.Change, _event?.Typing?.Start, _event?.Typing?.End);

        public bool IsInState(Moment then) => then.RecordWrites == _recordWrites && then.OtherWrites == _rowUndo.Count + _variableWrites && then.Messages == _messages.Count
            && then.Notes == _notes.Count && then.Key == KeyNow && then.Written.Count == _undo.Count && then.Unshown.Count == _unshown.Count
            && then.Written.All(w => XfaNodeState.Of(w.Key.Form!) == w.Value)
            && then.Unshown.All(u => _unshown.TryGetValue(u.Key, out var now) && Equals(now, u.Value));

        /// <summary>The object in whose <c>variables</c> a library is: names inside it are looked for from there.</summary>
        public ScriptNode OwnerOf(JsLibrary library) => _owners[library];

        /// <summary>The library <paramref name="script"/> is, for this instance of the object it belongs to.</summary>
        public JsLibrary Library(ScriptNode owner, XElement script)
        {
            var name = script.AttrOr("name", "");
            var place = Place(owner, name);
            var library = Libraries.Get(place, name, script.Value);
            _owners[library] = owner;
            _libraryUndo.TryAdd(library, library.Remembered);
            return library;
        }

        /// <summary>Where an object is: its element's place in the template, and which instance it is, if not the first.</summary>
        private static string PlaceOf(ScriptNode owner)
        {
            var place = string.Join('.', (owner.Form?.Element ?? owner.Body!).AncestorsAndSelf().Select(e => e.ElementsBeforeSelf().Count()));
            var depth = 0;
            for (var node = owner; node?.Form != null; node = node.Parent as ScriptNode, depth++)
            {
                var before = node.Parent!.Children.TakeWhile(c => c != node).Count(c => c is ScriptNode { Form: { } form } && form.Element == node.Form.Element);
                if (before > 0)
                    place += $"/{depth}:{before}";
            }
            return place;
        }

        public Action CheckDeadline { get; init; } = static () => { };

        public JsPart JsXfa => field ??= new JsPart("xfa",
            name => name switch
            {
                "form" => FormRoot,
                "host" => JsHostObject,
                "layout" => JsLayout,
                "event" => Root("$event"),
                "record" => Root("$record"),
                "connectionSet" => throw Online(),
                _ => null,
            },
            // Forms use xfa.resolveNode for what is around the script's own object too, without its whole path.
            call: (name, args) => ResolveCall(FormRoot, name, args) is not (null or JsNodeList { Count: 0 }) and var found && found != JsNull ? found
                : ResolveCall(Running ?? FormRoot, name, args));

        /// <summary>The object whose script runs.</summary>
        public ScriptNode? Running { get; set; }

        public JsPart JsApp => field ??= new JsPart("app", call: (name, args) => name == "alert" ? Alert(args) : throw Outside(name, args));

        private JsPart JsHostObject => field ??= new JsPart("xfa.host", name => name switch
        {
            "name" => "Excise",
            // Forms ask this to work around old versions of Acrobat, up to 9.
            "version" => 11d,
            "numPages" when _pageCount != null => (double)_pageCount.Ask(),
            // An event's script runs on the pages as they are, until it changes the form.
            "numPages" when ShownPages is { } pages && !ChangedAnything => (double)pages,
            _ => null,
        },
        call: (name, args) => name switch
        {
            "messageBox" => ShowMessage(args, buttons: 3),
            // Where the cursor goes and a sound change nothing the form holds.
            "setFocus" or "beep" => JsUndefined.Value,
            "resetData" when ForEvents => Reset(args),
            _ => throw Outside(name, args),
        });

        private static FormCalcRuntimeException Online() => new("it goes online, which a form can't do in excise.");

        /// <summary>What a form's script can't do here, in words for the person who pressed its button.</summary>
        private static FormCalcRuntimeException Outside(string name, IReadOnlyList<object?> args) => name switch
        {
            "gotoURL" or "launchURL" when args is [string address, ..] =>
                new($"it opens a web page, which a form can't do in excise: {(address.Length > 200 ? address[..200] + "…" : address)}"),
            "submitForm" or "mailForm" or "mailMsg" or "mailDoc" => new("it sends the form, which excise never does."),
            "print" => new("it prints the form. Use Print instead."),
            "execMenuItem" when args is [string item, ..] => new($"it uses a command of Acrobat's menu ({item})."),
            "exportData" or "importData" or "openDoc" => new("it reads or writes a file, which a form can't do in excise."),
            _ => NotAvailable(name + "()"),
        };

        /// <summary>
        /// <c>resetData</c>: give the fields of the objects named, or all, the value the form was made with. What a
        /// calculation works out follows by itself.
        /// </summary>
        private object Reset(IReadOnlyList<object?> args)
        {
            var whole = args is [] or [null or JsUndefined or "", ..];
            if (!whole && args[0] is not string)
                throw NotAvailable("resetData() for that");
            var named = whole ? [FormRoot] : ((string)args[0]!).Split(',').SelectMany(e => Resolve(FormRoot, e)).OfType<ScriptNode>().ToList();
            foreach (var node in named)
                ResetIn(node, 0);
            return JsUndefined.Value;

            void ResetIn(ScriptNode node, int depth)
            {
                XfaBudget.CheckDepth(depth);
                Visit();
                if (node.Form is { Kind: XfaNodeKind.Field or XfaNodeKind.ExclGroup } form)
                    ResetOne(node, form);
                else
                {
                    foreach (var child in node.Children.OfType<ScriptNode>())
                        ResetIn(child, depth + 1);
                }
            }

            void ResetOne(ScriptNode node, XfaFormNode form)
            {
                var kind = form.Kind == XfaNodeKind.ExclGroup ? "exclGroup" : XfaFieldMap.UiKind(form.Element);
                if (kind == "signature" && !whole)
                    throw new FormCalcRuntimeException("it clears a signature.");
                if (kind is "button" or "barcode" or "signature" || form.Element.Child("calculate") != null || !XfaFieldMap.IsBound(form.Element))
                    return;
                var first = Default(form);
                var now = form.Kind == XfaNodeKind.ExclGroup ? GroupValue(form) : kind == "checkButton" && !XfaValues.IsOn(form) ? first : form.Value;
                if (string.Equals(now ?? "", first ?? "", StringComparison.Ordinal))
                    return;
                if (kind == "imageEdit")
                    throw new FormCalcRuntimeException("it clears a picture.");
                Write(node, first);
            }

            static string? Default(XfaFormNode form)
            {
                if (form.Kind == XfaNodeKind.ExclGroup)
                    return form.Children.Where(m => m.Kind == XfaNodeKind.Field && Default(m) == XfaValues.OnValue(m)).Select(XfaValues.OnValue).FirstOrDefault();
                var made = new XfaFormNode(XfaNodeKind.Field, form.Element);
                XfaValues.ReadTemplateValue(form.Element, made);
                return made.Value;
            }
        }

        private JsPart JsLayout => field ??= new JsPart("xfa.layout", call: (name, args) => name switch
        {
            "pageCount" when _pageCount != null => (double)_pageCount.Ask(),
            "page" when PageNumber is { } page && args is [ScriptNode] => (double)page,
            _ => null,
        });

        private JsPart? JsEvent => _event == null ? null : field ??= new JsPart("xfa.event",
            name => _event.IsStarted ? (name == "target" ? _event.Target : null) : name switch
            {
                "newText" or "fullText" => _event.Typing?.NewText ?? _event.ShownText,
                "prevText" => _event.Typing?.Text ?? _event.PrevText,
                "target" => _event.Target,
                // The field has not been left yet. Afterwards excise doesn't know by which key it was.
                "commitKey" when _event.IsChange => 0d,
                "change" => _event.Key?.Change,
                "selStart" => (double?)_event.Key?.Start,
                "selEnd" => (double?)_event.Key?.End,
                _ => null,
            },
            (name, value) =>
            {
                if (name is not ("change" or "selStart" or "selEnd") || _event.Key is not { } key)
                    return false;
                switch (name, value)
                {
                    case ("change", null or string):
                        key.Change = (string?)value ?? "";
                        return true;
                    case ("change", double number):
                        key.Change = JsEngine.NumberText(number);
                        return true;
                    case ("selStart", double at):
                        key.Start = Math.Max(0, (int)Math.Min(at, int.MaxValue));
                        return true;
                    case ("selEnd", double at):
                        key.End = Math.Max(0, (int)Math.Min(at, int.MaxValue));
                        return true;
                    default:
                        return false;
                }
            });

        /// <summary>The page the page area being filled is on, from 1; null in the form's body, whose pages are not known yet.</summary>
        public int? PageNumber { get; init; }

        private Dictionary<XfaFormNode, string>? _paths;

        /// <summary>Where an object is, as <c>somExpression</c> says it and <c>resolveNode</c> reads it.</summary>
        public string ExpressionOf(ScriptNode node)
        {
            _paths ??= XfaFormSom.Paths(Merged, new XfaBudget(XfaEventScripts.TimeLimit, CancellationToken.None));
            return "xfa[0].form[0]." + _paths[node.Form!];
        }

        /// <summary>An object a name with <c>$</c> stands for.</summary>
        public object Root(string name) => name switch
        {
            "$form" => FormRoot,
            "$host" => JsHostObject,
            "$layout" => JsLayout,
            "$event" => JsEvent ?? throw NotAvailable(name),
            "$record" => RecordRoot ?? throw NotAvailable(name),
            _ => throw NotAvailable(name),
        };

        /// <summary>Count one object looked at; a search over a large form inside a script costs time, not script steps.</summary>
        private void Visit()
        {
            if ((++_visits & 0x3FF) == 0)
                CheckDeadline();
        }

        /// <summary>
        /// The objects named <paramref name="name"/> that belong to <paramref name="scope"/>. A nameless subform
        /// and its like are looked through (XFA 3.3 p95).
        /// </summary>
        private IReadOnlyList<ScriptNode> Named(ScriptNode scope, string name)
        {
            if (_named.TryGetValue((scope, name), out var known))
                return known;
            var found = new List<ScriptNode>();
            var transparent = new List<ScriptNode>();
            Look(scope, 0);
            return _named[(scope, name)] = found.Count > 0 ? found : transparent;

            void Look(ScriptNode parent, int depth)
            {
                XfaBudget.CheckDepth(depth);
                foreach (var child in parent.Children.OfType<ScriptNode>())
                {
                    Visit();
                    if (child.Form is { IsContainer: true } form && XfaFormSom.IsTransparent(form))
                    {
                        // Its own name is still one that a form can use.
                        if (child.Name == name)
                            transparent.Add(child);
                        Look(child, depth + 1);
                    }
                    else if (child.Name == name)
                        found.Add(child);
                }
            }
        }

        /// <summary>A name on its own: looked for in the script's object, then around it, outwards (XFA 3.3 p108).</summary>
        public object? Search(ScriptNode context, string name)
        {
            for (ScriptNode? scope = context; scope != null && scope != Xfa; scope = scope.Parent as ScriptNode)
            {
                var matches = Named(scope, name);
                if (matches.Count > 0)
                    return matches.FirstOrDefault(m => IsWithin(context, m)) ?? matches[0];
                if (Member(scope, name) is { } member)
                    return member;
            }
            return null;
        }

        private static bool IsWithin(IFcObject? inner, ScriptNode outer)
        {
            for (; inner != null; inner = inner.Parent)
            {
                if (ReferenceEquals(inner, outer))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// What <c>scope.name</c> is when it is an object: a child, <c>_name</c> for a child's instances, or a
        /// variable of the form. Null when there is none.
        /// </summary>
        public object? Member(ScriptNode scope, string name)
        {
            if (Named(scope, name) is [var first, ..])
                return first;
            if (name.StartsWith('_') && Section(scope, name[1..]) is { } section)
                return section;
            if (name.StartsWith('_') && scope.Form is { } around && HasSubformSet(around.Element, name[1..]))
                throw new FormCalcRuntimeException($"it adds or removes '{name[1..]}', a set of sections, which excise doesn't do.");
            if (scope.Form is { } form && HasSubformSet(form.Element, name))
                return new JsPart(name, inner => Member(scope, inner), call: (method, args) => ResolveCall(scope, method, args));
            if (name == "variables" && scope.Form is { Kind: XfaNodeKind.Subform })
                return new JsPart(name, inner => VariableOf(scope, inner));
            return VariableOf(scope, name);
        }

        private object? VariableOf(ScriptNode scope, string name)
        {
            var variable = (scope.Form?.Element ?? scope.Body)?.Child("variables")?.Elements().FirstOrDefault(v => v.Attr("name") == name);
            return variable switch
            {
                null => null,
                { Name.LocalName: "script" } => ClientSource(variable) is { JavaScript: true } ? Library(scope, variable) : throw new FormCalcRuntimeException(
                    $"it uses the form's own script '{name}', which excise doesn't run."),
                _ => new JsPart(name, property => property == "value" ? Libraries.Variable(Place(scope, name)) ?? variable.Value : null,
                    (property, value) => property == "value" && SetVariable(Place(scope, name), value switch
                    {
                        string text => text,
                        double number => JsEngine.NumberText(number),
                        null => "",
                        _ => null,
                    })),
            };
        }

        /// <summary>Write one of the form's variables. It lasts while the form is open, as those of its own scripts do.</summary>
        private bool SetVariable(string place, string? value)
        {
            if (value == null)
                return false;
            var before = Libraries.Variable(place);
            if (value != before)
            {
                if (_variableUndo.TryAdd(place, before))
                    CheckDeadline();
                Libraries.SetVariable(place, value);
                _variableWrites++;
            }
            ChangedAnything = true;
            return true;
        }

        private readonly Dictionary<string, string?> _variableUndo = new(StringComparer.Ordinal);
        private int _variableWrites;

        private string Place(ScriptNode owner, string name) =>
            _places.TryGetValue((owner, name), out var place) ? place : _places[(owner, name)] = PlaceOf(owner) + "#" + name;

        /// <summary>A subform set is no object of the merged form: real forms use its name all the same, and find its subforms there.</summary>
        private static bool HasSubformSet(XElement element, string name) =>
            element.ChildrenNamed("subformSet").Any(set => set.Attr("name") == name || HasSubformSet(set, name));

        public IEnumerable<ScriptNode> SameName(ScriptNode node)
        {
            var scope = node.Parent as ScriptNode;
            while (scope is { Form: { } form } && XfaFormSom.IsTransparent(form) && scope.Parent is ScriptNode { Form: not null } outer)
                scope = outer;
            return scope == null ? [node] : Named(scope, node.Name);
        }

        /// <summary><c>resolveNode</c> and <c>resolveNodes</c>; null for another method.</summary>
        public object? ResolveCall(ScriptNode start, string name, IReadOnlyList<object?> args)
        {
            if (name is not ("resolveNode" or "resolveNodes") || args is not [string expression])
                return null;
            var found = Resolve(start, expression);
            return name == "resolveNodes" ? new JsNodeList(found) : found.Count > 0 ? found[0] : JsNull;
        }

        /// <summary>The answer null, where a bare null says "no such method".</summary>
        public static readonly object JsNull = new();

        /// <summary>
        /// The objects a SOM expression names: dotted names, each with an optional <c>[n]</c> or <c>[*]</c>. Any
        /// other form of expression ends the script.
        /// </summary>
        private List<object> Resolve(ScriptNode start, string expression)
        {
            var current = new List<object>();
            var first = true;
            foreach (var step in expression.Trim().Split('.'))
            {
                var open = step.IndexOf('[');
                var name = open < 0 ? step : step[..open];
                var index = open < 0 ? "0" : step[(open + 1)..].TrimEnd(']').Trim();
                var number = 0;
                if (name.Length == 0 || (name.Contains('#') && name is not ("#items" or "#text")) || (index != "*"
                    && !int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out number)))
                    throw NotAvailable($"the expression \"{expression}\"");

                var matches = new List<object>();
                if (first)
                {
                    if (name[0] == '#')
                        matches.AddRange(Under(start, name));
                    else if (name is "$" or "this")
                        matches.Add(start);
                    else if (name == "xfa")
                        matches.Add(JsXfa);
                    else if (name.StartsWith('$'))
                        matches.Add(Root(name));
                    else
                    {
                        for (ScriptNode? scope = start; scope != null && scope != Xfa && matches.Count == 0; scope = scope.Parent as ScriptNode)
                            matches.AddRange(Under(scope, name));
                    }
                }
                else
                {
                    foreach (var parent in current)
                        matches.AddRange(Under(parent, name));
                }
                first = false;
                current = index == "*" ? matches : number < matches.Count ? [matches[number]] : [];
                if (current.Count == 0)
                    break;
            }
            return current;

            IEnumerable<object> Under(object parent, string name) => parent switch
            {
                ScriptNode node when name == "#items" => node.ItemLists(),
                ScriptNode node when Named(node, name) is { Count: > 0 } children => children,
                ScriptNode { Form.Kind: XfaNodeKind.Field } node when name == "caption" => [node.Part(name)],
                ScriptNode node => Member(node, name) is { } member ? [member]
                    : name is "rawValue" or "presence" or "access" ? throw NotAvailable($"the expression \"{expression}\"") : [],
                RecordNode record => record.Children.Where(c => c.Name == name),
                JsItemList list => name == "#text" ? list.Texts() : throw NotAvailable($"the expression \"{expression}\""),
                JsPart part when name == "#text" => part.TryGet("text", out var text) ? [text!] : [],
                JsPart part => part.TryGet(name, out var value) && value != null ? [value] : [],
                _ => [],
            };
        }

        private object Alert(IReadOnlyList<object?> args) => args is [IReadOnlyDictionary<string, object?> named, ..]
            ? ShowMessage([named.GetValueOrDefault("cMsg"), null, null, named.GetValueOrDefault("nType", 0d)], buttons: 3)
            : ShowMessage(args, buttons: 2);

        /// <summary>
        /// Keep a message for the person. One with a choice of buttons is a question, which ends the script where
        /// nobody can be asked: it needs the answer to go on.
        /// </summary>
        private object ShowMessage(IReadOnlyList<object?> args, int buttons)
        {
            var text = args.Count == 0 ? "" : args[0] switch
            {
                string s => s,
                double d => JsEngine.NumberText(d),
                bool b => b ? "true" : "false",
                _ => "",
            };
            text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (text.Length > MaxMessageLength)
                text = text[..MaxMessageLength] + "…";
            if (args.Count > buttons && args[buttons] is not (null or JsUndefined or 0d))
            {
                return args[buttons] is 1d or 2d or 3d && Questions != null
                    ? (double)Questions.Ask(new XfaQuestion(text, (XfaQuestionButtons)(int)(double)args[buttons]!))
                    : throw new FormCalcRuntimeException("it asks a question, which excise can't show.");
            }
            if (text.Length > 0 && _messages.Count < XfaReport.MaxMessages)
                _messages.Add(text);
            return 1d;   // OK
        }

        /// <summary>A color or border the page does not show: remembered for the script and reported once.</summary>
        public bool WriteUnshown(ScriptNode node, string property, object? value)
        {
            _unshown[(node, property)] = value;
            _notes.Add("the form's JavaScript changes colors, tooltips or error messages that excise doesn't show");
            return true;
        }

        public object ReadUnshown(ScriptNode node, string property) =>
            _unshown.TryGetValue((node, property), out var value) ? value ?? JsNull : throw NotAvailable(property);
    }

    private sealed partial class ScriptNode : IJsObject
    {
        private Dictionary<string, JsPart>? _parts;

        /// <summary>The subform a header or footer belongs to, which is not in its reach but for the name and variables.</summary>
        public XElement? Body { get; init; }

        /// <summary>The element that says whether the value is a number, and the caption, font and tooltip.</summary>
        private XElement? Template => Form?.Element;

        bool IJsObject.TryGet(string name, out object? value)
        {
            _model.CheckThere(this);
            value = _model.Member(this, name) ?? Property(name);
            if (ReferenceEquals(value, ScriptModel.JsNull))
                value = null;
            return true;
        }

        private object Property(string name)
        {
            switch (name)
            {
                case "name": return Name;
                case "className": return ClassName;
                case "parent" when Parent != null: return Parent;
                case "nodes": return new JsNodeList(Children);
                // Many forms leave out the brackets, and then nothing happens in Acrobat either.
                case "recalculate" when this == _model.FormRoot: return new JsPart(name, call: (_, _) => _model.Recalculate());
            }
            if (Form == null)
                throw NotAvailable(name);
            switch (name)
            {
                case "rawValue" when Form.Kind is XfaNodeKind.Field or XfaNodeKind.Draw or XfaNodeKind.ExclGroup:
                    return Value() ?? ScriptModel.JsNull;
                case "formattedValue" when Form.Kind == XfaNodeKind.Field:
                    _model.CheckKnown(this);
                    return Form.Value is { Length: > 0 } ? XfaFieldPictures.Display(Form.Element, Form.Value) : ScriptModel.JsNull;
                case "isNull" when Form.Kind is XfaNodeKind.Field or XfaNodeKind.ExclGroup:
                    return Value() == null;
                case "presence":
                    _model.CheckKnown(this);
                    return Form.Presence;
                case "somExpression": return _model.ExpressionOf(this);
                case "access": return Form.AccessOverride ?? Template.AttrOr("access", "open");
                case "mandatory" when Form.Kind is XfaNodeKind.Field or XfaNodeKind.ExclGroup:
                    return Form.NullTestOverride ?? Template!.Child("validate").AttrOr("nullTest", "disabled");
                case "index" or "instanceIndex":
                    return (double)Math.Max(0, _model.SameName(this).TakeWhile(n => n != this).Count());
                case "instanceManager" when Form.Kind == XfaNodeKind.Subform:
                    return _model.Manager((ScriptNode)Parent!, Form.Element);
                case "selectedIndex" when IsChoiceList:
                    return (double)Items.FindIndex(i => i.Save == Form.Value);
                case "length" when IsChoiceList: return (double)Items.Count;
                case "fontColor": return Color;
                case "caption" or "value" or "font" or "assist" or "border": return Part(name);
            }
            // A section without a row, and what no script has set yet: undefined, as in Acrobat.
            if (_model.HasSection(this, name))
                return JsUndefined.Value;
            if (XfaOwnValues.TryGet(Form.OwnValues, name, out var own))
                return own ?? ScriptModel.JsNull;
            return XfaOwnValues.IsOwnName(name) && _model.OwnNames.Contains(name) ? JsUndefined.Value : _model.ReadUnshown(this, name);
        }

        private bool IsChoiceList => Form is { Kind: XfaNodeKind.Field } && Template!.Child("ui")?.Child("choiceList") != null;

        /// <summary>
        /// What <c>#items</c> finds: the list's first column, and the second when what is shown and what is saved are
        /// apart. The template's order says which is which.
        /// </summary>
        public IEnumerable<JsItemList> ItemLists()
        {
            if (!IsChoiceList)
                throw NotAvailable($"the items of '{Name}'");
            var columns = Template!.ChildrenNamed("items").ToList();
            var savedFirst = columns.Count > 1 && columns[0].Attr("save") == "1";
            var lists = new List<JsItemList> { new(this, savedFirst) };
            if (columns.Count > 1 || Items.Exists(i => i.Display != i.Save))
                lists.Add(new JsItemList(this, !savedFirst));
            return lists;
        }

        public List<XfaItem> Items => [.. XfaValues.ChoiceItems(Form!)];

        /// <summary>Give the list these items, until the form is closed. They are the form's own again when a script fails.</summary>
        public object SetItems(List<XfaItem> items)
        {
            var text = XfaListItems.Write(items) ?? throw new FormCalcRuntimeException($"it gives '{Name}' too many items.");
            _model.Change(this, Form!.ItemsOverride == text, f => f.ItemsOverride = text);
            return JsUndefined.Value;
        }

        private object AddItem(object? display, object? save)
        {
            var shown = Text(display);
            return SetItems([.. Items, new XfaItem(shown, save is null or JsUndefined ? shown : Text(save))]);

            static string Text(object? value) => value switch
            {
                string s => s,
                double d => JsEngine.NumberText(d),
                _ => throw NotAvailable("addItem() without a text"),
            };
        }

        /// <summary>Whether there was such an item.</summary>
        public bool DeleteItem(double index)
        {
            if (ItemAt(index) == null)
                return false;
            var items = Items;
            items.RemoveAt((int)index);
            SetItems(items);
            return true;
        }

        /// <summary>
        /// The value as JavaScript has it: null when empty, and a number in a field for numbers. Only so is
        /// <c>a.rawValue + b.rawValue</c> a sum and not "12" and "3" side by side.
        /// </summary>
        private object? Value()
        {
            _model.CheckKnown(this);
            if (_model.Recalculated && Form!.Element.Child("calculate") != null)
                throw new FormCalcRuntimeException($"it reads '{Name}' right after asking for it to be worked out again.");
            var text = Form!.Kind == XfaNodeKind.ExclGroup ? GroupValue(Form) : Form.Value;
            if (string.IsNullOrEmpty(text))
                return null;
            return IsNumeric && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : text;
        }

        private bool IsNumeric => Form is { Kind: XfaNodeKind.Field } && XfaValidation.DataType(Form.Element) != null;

        bool IJsObject.TrySet(string name, object? value)
        {
            _model.CheckThere(this);
            var written = Form != null && _model.Member(this, name) == null && name switch
            {
                "rawValue" => SetValue(value),
                "presence" => _model.WritePresence(this, value as string ?? ""),
                "access" => value is string access && XfaScriptState.IsAccess(access)
                    && _model.Change(this, Form.AccessOverride == access, f => f.AccessOverride = access),
                "mandatory" when Form.Kind is XfaNodeKind.Field or XfaNodeKind.ExclGroup => value is string test
                    && XfaScriptState.IsNullTest(test) && _model.Change(this, Form.NullTestOverride == test, f => f.NullTestOverride = test),
                "fontColor" when Form.Kind is XfaNodeKind.Field or XfaNodeKind.Draw => SetColor(value),
                "fillColor" or "borderColor" or "formatMessage" or "validationMessage" or "mandatoryMessage" => _model.WriteUnshown(this, name, value),
                _ => XfaOwnValues.IsOwnName(name) && XfaOwnValues.With(Form.OwnValues, name, value) is { } own
                    && _model.Change(this, Form.OwnValues == own, f => f.OwnValues = own),
            };
            return written ? true : throw new FormCalcRuntimeException(
                $"excise does not let scripts set '{name}' of '{Name}'{(value is string or double ? " to that" : "")}.");
        }

        /// <summary>Set the value; false when this object cannot hold it.</summary>
        public bool SetValue(object? value)
        {
            string? text;
            switch (value)
            {
                case null: text = null; break;
                case string s: text = s; break;
                case double d when IsNumeric: text = double.IsFinite(d) ? FormCalcValue.NumberToText(d) : "NaN"; break;
                case double d: text = JsEngine.NumberText(d); break;
                default: return false;
            }
            if (IsNumeric)
            {
                if (string.IsNullOrWhiteSpace(text))
                    text = null;
                else if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                    throw new FormCalcRuntimeException($"what it works out for '{Name}' is not a number.");
            }
            return Form is { Kind: XfaNodeKind.ExclGroup } && !_model.ForEvents ? Choose(text) : _model.Write(this, text);
        }

        /// <summary>While the form opens a group's value is its members', as the layout reads them.</summary>
        private bool Choose(string? text)
        {
            var members = Children.OfType<ScriptNode>().Where(m => m.Form is { Kind: XfaNodeKind.Field }).ToList();
            if (!string.IsNullOrEmpty(text) && !members.Exists(m => XfaValues.OnValue(m.Form!) == text))
                return false;
            return members.TrueForAll(m => _model.Write(m,
                !string.IsNullOrEmpty(text) && XfaValues.OnValue(m.Form!) == text ? text : XfaValues.OffValue(m.Form!)));
        }

        bool IJsObject.TryCall(string name, IReadOnlyList<object?> args, out object? result)
        {
            _model.CheckThere(this);
            result = name switch
            {
                "valueOf" or "toString" => throw new FormCalcRuntimeException($"it uses '{Name}' itself as a value."),
                "getDisplayItem" when IsChoiceList && args is [double i, ..] => ItemAt(i)?.Display ?? ScriptModel.JsNull,
                "getSaveItem" when IsChoiceList && args is [double i, ..] => ItemAt(i)?.Save ?? ScriptModel.JsNull,
                "boundItem" when IsChoiceList && args is [string shown, ..] =>
                    Items.Where(i => i.Display == shown).Select(i => i.Save).FirstOrDefault(shown),
                "clearItems" when IsChoiceList && args.Count == 0 => SetItems([]),
                "addItem" when IsChoiceList && args.Count is 1 or 2 => AddItem(args[0], args.Count > 1 ? args[1] : null),
                "deleteItem" when IsChoiceList && args is [double i] => DeleteItem(i),
                "recalculate" when this == _model.FormRoot => _model.Recalculate(),
                "execEvent" when Form != null && args is [string activity] => _model.Start(this, activity),
                "execInitialize" or "execCalculate" when Form != null && args.Count == 0 => _model.Start(this, name[4..].ToLowerInvariant()),
                _ => _model.ResolveCall(this, name, args),
            };
            if (result == null)
                throw NotAvailable(name + "()");
            if (ReferenceEquals(result, ScriptModel.JsNull))
                result = null;
            return true;
        }

        private XfaItem? ItemAt(double index) => index >= 0 && index < Items.Count && index == Math.Floor(index) ? Items[(int)index] : null;

        /// <summary>
        /// A step into the object's template such as <c>caption.value.text.value</c>. The text of a caption or
        /// label can be read; a field's caption, the color of the text and, as the form opens, the tooltip can be set as well.
        /// </summary>
        public JsPart Part(string path)
        {
            _parts ??= new Dictionary<string, JsPart>(StringComparer.Ordinal);
            if (!_parts.TryGetValue(path, out var part))
                _parts[path] = part = new JsPart(path, name => Step(path + "." + name), (name, value) => SetStep(path + "." + name, value));
            return part;
        }

        private object? Step(string path) => path switch
        {
            "caption.value" or "caption.value.text" or "caption.font" or "caption.font.fill" or "caption.font.fill.color"
                or "border.fill" or "border.fill.color" or "border.edge" or "border.edge.color" or "value.text" or "font.fill" or "font.fill.color" or "assist.toolTip" => Part(path),
            "caption.value.text.value" => Form!.CaptionOverride ?? Template!.Child("caption")?.Child("value")?.Child("text")?.Value ?? "",
            "value.text.value" => Form!.Value ?? "",
            "font.fill.color.value" => Color,
            "caption.font.fill.color.value" or "border.fill.color.value" or "border.edge.color.value" or "border.presence"
                or "border.fill.presence" or "border.edge.presence" or "border.edge.thickness" => _model.ReadUnshown(this, path),
            "assist.toolTip.value" => Form!.ToolTipOverride ?? Template!.Child("assist")?.Child("toolTip")?.Value ?? "",
            _ => null,
        };

        private string CaptionFont(string attribute, string missing) => Template!.Child("caption")?.Child("font")?.Attr(attribute)
            ?? Template!.Child("font").AttrOr(attribute, missing);

        private bool SetStep(string path, object? value) => path switch
        {
            "font.fill.color.value" => SetColor(value),
            "caption.font.fill.color.value" or "border.fill.color.value" or "border.edge.color.value" or "border.presence"
                or "border.fill.presence" or "border.edge.presence" or "border.edge.thickness" => _model.WriteUnshown(this, path, value),
            "caption.value.text" or "caption.value.text.value" when Form!.Kind == XfaNodeKind.Field && Template!.Child("caption") != null =>
                value is string caption && XfaScriptState.IsCaption(caption)
                    && _model.Change(this, Form.CaptionOverride == caption, f => f.CaptionOverride = caption),
            // The caption's own font again. Another one would need its letters too, which the page may not have.
            "caption.font.typeface" => value is string face && face == CaptionFont("typeface", "Courier"),
            "caption.font.size" => value is string size && size == CaptionFont("size", "10pt"),
            "assist.toolTip.value" when _model.ForEvents => _model.WriteUnshown(this, path, value),
            "assist.toolTip.value" => value is string text && _model.Change(this, Form!.ToolTipOverride == text, f => f.ToolTipOverride = text),
            _ => false,
        };
    }

    /// <summary>An object a script passes through: what it has, what it lets a script set and what it can do. Anything else ends the script.</summary>
    private sealed class JsPart(string path, Func<string, object?>? get = null, Func<string, object?, bool>? set = null,
        Func<string, IReadOnlyList<object?>, object?>? call = null) : IJsObject
    {
        public bool TryGet(string name, out object? value)
        {
            value = get?.Invoke(name) ?? throw NotAvailable($"{path}.{name}");
            if (ReferenceEquals(value, ScriptModel.JsNull))
                value = null;
            return true;
        }

        public bool TrySet(string name, object? value) => set?.Invoke(name, value) == true ? true : throw NotAvailable($"{path}.{name}");

        public bool TryCall(string name, IReadOnlyList<object?> arguments, out object? result)
        {
            result = call?.Invoke(name, arguments) ?? throw NotAvailable(name.Length == 0 ? path : $"{path}.{name}()");
            if (ReferenceEquals(result, ScriptModel.JsNull))
                result = null;
            return true;
        }
    }

    /// <summary>One column of a choice list's items: what is shown, or what is saved.</summary>
    private sealed class JsItemList(ScriptNode list, bool saved) : IJsObject
    {
        public IReadOnlyList<object> Texts() =>
            [.. list.Items.Select((item, i) => new JsItemText(list, i, saved ? item.Save : item.Display))];

        public bool TryGet(string name, out object? value)
        {
            value = name == "nodes" ? new JsNodeList(Texts(), Remove) : throw NotAvailable($"#items.{name}");
            return true;
        }

        /// <summary>Take out an item. Taken out of one of two columns, the other would no longer fit, so that ends the script.</summary>
        private void Remove(object item)
        {
            if (item is not JsItemText text || text.List != list || list.ItemLists().Count() > 1 || !Texts().Any(t => ((JsItemText)t).IsSame(text)))
                throw NotAvailable("nodes.remove() of this item");
            list.DeleteItem(text.Index);
        }

        public bool TrySet(string name, object? value) => throw NotAvailable($"#items.{name}");

        public bool TryCall(string name, IReadOnlyList<object?> arguments, out object? result) => throw NotAvailable($"#items.{name}()");
    }

    /// <summary>One item of a choice list, as it was when the script asked for it.</summary>
    private sealed class JsItemText(ScriptNode list, int index, string text) : IJsObject
    {
        public ScriptNode List => list;

        public int Index => index;

        public bool IsSame(JsItemText other) => index == other.Index && text == other.Text;

        private string Text => text;

        public bool TryGet(string name, out object? value)
        {
            value = name == "value" ? text : throw NotAvailable($"#items.#text.{name}");
            return true;
        }

        public bool TrySet(string name, object? value) => throw NotAvailable($"writing #items.#text.{name}");

        public bool TryCall(string name, IReadOnlyList<object?> arguments, out object? result) => throw NotAvailable($"#items.#text.{name}()");
    }

    /// <summary>The objects <c>resolveNodes</c> found, or an object's <c>nodes</c>.</summary>
    /// <param name="remove">Takes one out, where that can be done.</param>
    private sealed class JsNodeList(IReadOnlyList<object> items, Action<object>? remove = null) : IJsObject
    {
        public int Count => items.Count;

        public bool TryGet(string name, out object? value)
        {
            value = name == "length" ? (double)items.Count : throw NotAvailable($"nodes.{name}");
            return true;
        }

        public bool TrySet(string name, object? value) => throw NotAvailable($"nodes.{name}");

        public bool TryCall(string name, IReadOnlyList<object?> arguments, out object? result)
        {
            if (name == "remove" && remove != null && arguments is [{ } item])
            {
                remove(item);
                result = JsUndefined.Value;
                return true;
            }
            if (name != "item" || arguments is not [double index])
                throw NotAvailable($"nodes.{name}()");
            result = index >= 0 && index < items.Count ? items[(int)index] : null;
            return true;
        }
    }

    /// <summary>The form's data: JavaScript reads it, and writes the values and types that are there (#2633).</summary>
    private sealed partial class RecordNode : IJsObject
    {
        bool IJsObject.TryGet(string name, out object? value)
        {
            value = Children.FirstOrDefault(c => c.Name == name);
            return value != null || (name is "value" or "name" && TryGetProperty(name, out value))
                ? true : throw NotAvailable($"$record.{name}");
        }

        bool IJsObject.TrySet(string name, object? value) =>
            name is "value" or "typeName" && value is null or string or double or bool && Children.All(c => c.Name != name)
                && TrySetProperty(name, value switch { double d => JsEngine.NumberText(d), bool b => b ? "true" : "false", _ => value ?? "" })
                ? true : throw NotAvailable($"writing $record.{name}");

        bool IJsObject.TryCall(string name, IReadOnlyList<object?> arguments, out object? result) =>
            throw NotAvailable($"$record.{name}()");
    }
}
