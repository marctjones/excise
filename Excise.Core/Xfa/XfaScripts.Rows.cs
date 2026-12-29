using System.Xml.Linq;
using Excise.Core.Xfa.FormCalc;
using Excise.XfaJavaScript;

namespace Excise.Core.Xfa;

/// <summary>Rows a script added or removed one after the other: each names its section or row in the form as it was before the first.</summary>
internal sealed record XfaRowChange(bool Add, List<string> Expressions);

/// <summary>
/// #2920: a script adds and removes instances of a repeating subform through its instance manager. The form
/// the script works on changes at once, so that it finds its new row; what is stored is the same change to the
/// data that the Form rows panel makes (<see cref="XfaRepeatingInstances"/>).
/// </summary>
internal static partial class XfaScripts
{
    /// <summary>Rows one script may add.</summary>
    internal const int MaxAddedRows = 1_000;

    private sealed partial class ScriptModel
    {
        private readonly List<XfaRowChange> _rows = new();
        private readonly List<Action> _rowUndo = new();
        private readonly HashSet<ScriptNode> _addedRows = new();
        private readonly HashSet<ScriptNode> _removedRows = new();
        private int _rowsAdded;

        /// <summary>The paths before the latest of <see cref="_rows"/>.</summary>
        private Dictionary<XfaFormNode, string>? _rowPaths;

        /// <summary>Makes a row from its template subform; null where scripts can't add rows.</summary>
        public Func<XElement, XfaFormNode>? NewRow { get; init; }

        /// <summary>What the running script did to rows, in order.</summary>
        public IReadOnlyList<XfaRowChange> Rows => _rows;

        private XfaFormNode Merged => FormRoot.Children.OfType<ScriptNode>().First().Form!;

        /// <summary><c>_Name</c> or <c>instanceManager</c>: the rows made from <paramref name="element"/> in <paramref name="parent"/>.</summary>
        public JsPart Manager(ScriptNode parent, XElement element) => new("instanceManager",
            name => name switch
            {
                "count" => (double)Instances(parent, element).Count,
                "min" => (double)XfaMerge.Occur(element).Min,
                "max" => (double)XfaMerge.Occur(element).Max,
                _ => null,
            },
            call: (name, args) => (name, args) switch
            {
                ("addInstance" or "removeInstance" or "setInstances" or "insertInstance" or "moveInstance", _) when NewRow == null =>
                    throw new FormCalcRuntimeException("it adds, moves or removes rows, which excise lets only buttons and entries do."),
                ("addInstance", _) => Add(parent, element),
                ("removeInstance", [double index, ..]) => Remove(parent, element, index),
                ("setInstances", [double count, ..]) => SetCount(parent, element, count),
                _ => null,
            });

        /// <summary>The section named <paramref name="name"/> in <paramref name="scope"/>, which may have no row; null when there is none.</summary>
        private JsPart? Section(ScriptNode scope, string name)
        {
            if (Named(scope, name) is [{ Parent: ScriptNode parent } first, ..])
                return Manager(parent, first.Form!.Element);
            return Look(scope, 0);

            JsPart? Look(ScriptNode node, int depth)
            {
                XfaBudget.CheckDepth(depth);
                if (node.Form is not { } form)
                    return null;
                if (Subform(form.Element, name) is { } element)
                    return Manager(node, element);
                foreach (var child in node.Children.OfType<ScriptNode>())
                {
                    Visit();
                    if (child.Form is { IsContainer: true } inner && XfaFormSom.IsTransparent(inner) && Look(child, depth + 1) is { } found)
                        return found;
                }
                return null;
            }

            static XElement? Subform(XElement container, string name) =>
                container.ChildrenNamed("subform").FirstOrDefault(s => s.Attr("name") == name)
                ?? container.ChildrenNamed("subformSet").Select(set => Subform(set, name)).FirstOrDefault(s => s != null);
        }

        /// <summary>The template has a subform of this name here, which now has no row.</summary>
        public bool HasSection(ScriptNode scope, string name) => Named(scope, name).Count == 0 && Section(scope, name) != null;

        private static List<ScriptNode> Instances(ScriptNode parent, XElement element) =>
            [.. parent.Children.OfType<ScriptNode>().Where(c => ReferenceEquals(c.Form?.Element, element))];

        private ScriptNode Add(ScriptNode parent, XElement element)
        {
            var name = element.AttrOr("name", "");
            CheckThere(parent);
            var rows = Instances(parent, element);
            if (element.Name.LocalName != "subform" || parent.Form is not { } parentForm)
                throw NotAvailable("addInstance() for that");
            if (XfaMerge.Occur(element).Max is >= 0 and var max && rows.Count >= max)
                throw new FormCalcRuntimeException($"it adds a row to '{name}', which has {max} at most.");
            if (_rowsAdded++ >= MaxAddedRows || rows.Count >= XfaBudget.MaxInstancesPerSubform)
                throw new FormCalcRuntimeException($"it was stopped for adding too many rows to '{name}'.");

            Record(add: true, paths => rows.Select(r => paths.GetValueOrDefault(r.Form!)).FirstOrDefault(p => p != null)
                ?? (paths.TryGetValue(parentForm, out var path) && path.Length > 0 && name.Length > 0 && !name.Contains('.') ? path + "." + name : null), name);
            var form = NewRow!(element);
            var row = Wrap(form, parent, []);
            var at = rows.Count > 0 ? parentForm.Children.IndexOf(rows[^1].Form!) + 1
                : parentForm.Children.FindIndex(c => c.Element.AncestorsAndSelf().Last() == element.AncestorsAndSelf().Last() && element.IsBefore(c.Element));
            Insert(parent, at < 0 ? parentForm.Children.Count : at, row);
            _rowUndo.Add(() => TakeOut(parent, row));
            _addedRows.Add(row);
            RowsChanged();
            return row;
        }

        private object Remove(ScriptNode parent, XElement element, double index)
        {
            var name = element.AttrOr("name", "");
            CheckThere(parent);
            var rows = Instances(parent, element);
            if (!(index >= 0 && index < rows.Count && index == Math.Floor(index)))
                throw new FormCalcRuntimeException($"it removes a row of '{name}' that isn't there.");
            if (XfaMerge.Occur(element).Min is var min && rows.Count <= min)
                throw new FormCalcRuntimeException($"it removes a row of '{name}', which has {min} at least.");
            // What such a script remembers is kept by the row's place, and the places change.
            if (element.DescendantsAndSelf().Any(e => e.Name.LocalName == "variables" && e.Child("script") != null))
                throw new FormCalcRuntimeException($"it removes a row of '{name}', and those rows have scripts of their own that excise can't move.");

            var row = rows[(int)index];
            Record(add: false, paths => paths.GetValueOrDefault(row.Form!), name);
            var at = TakeOut(parent, row);
            _rowUndo.Add(() => Insert(parent, at, row));
            _removedRows.Add(row);
            RowsChanged();
            return JsUndefined.Value;
        }

        private object SetCount(ScriptNode parent, XElement element, double count)
        {
            if (!(count >= 0 && count <= XfaBudget.MaxInstancesPerSubform && count == Math.Floor(count)))
                throw NotAvailable("setInstances() for that");
            int now;
            while ((now = Instances(parent, element).Count) != (int)count)
            {
                CheckDeadline();
                if (now < count)
                    Add(parent, element);
                else
                    Remove(parent, element, now - 1);
            }
            return JsUndefined.Value;
        }

        private static void Insert(ScriptNode parent, int at, ScriptNode row)
        {
            parent.Form!.Children.Insert(at, row.Form!);
            parent.InsertChild(at, row);
        }

        private static int TakeOut(ScriptNode parent, ScriptNode row)
        {
            var at = parent.Form!.Children.IndexOf(row.Form!);
            parent.Form.Children.RemoveAt(at);
            parent.RemoveChildAt(at);
            return at;
        }

        /// <summary>Note the change by a name the form had before it. Changes of one kind are stored together as long as such a name exists.</summary>
        private void Record(bool add, Func<Dictionary<XfaFormNode, string>, string?> nameIn, string name)
        {
            CheckDeadline();
            var expression = _rows.Count > 0 && _rows[^1].Add == add ? nameIn(_rowPaths!) : null;
            if (expression == null)
            {
                _rowPaths = XfaFormSom.Paths(Merged, new XfaBudget(XfaEventScripts.TimeLimit, CancellationToken.None));
                expression = nameIn(_rowPaths) ?? throw new FormCalcRuntimeException($"it adds or removes rows of '{name}', which excise can't address.");
                _rows.Add(new XfaRowChange(add, []));
            }
            _rows[^1].Expressions.Add(expression);
        }

        private void RowsChanged()
        {
            _named.Clear();
            _paths = null;
            _changed = ChangedAnything = true;
        }

        /// <summary>End a script that goes on with a row it has removed.</summary>
        public void CheckThere(ScriptNode node)
        {
            if (_removedRows.Count > 0 && IsIn(_removedRows, node) != null)
                throw new FormCalcRuntimeException($"it uses '{node.Name}' after removing its row.");
        }

        /// <summary>
        /// End a script that asks a row it has just added for something the row's own scripts work out: they run when
        /// the script is done.
        /// </summary>
        public void CheckKnown(ScriptNode node)
        {
            if (_addedRows.Count > 0 && IsIn(_addedRows, node) is { } row && !_remembered.Contains(node)
                && !node.Children.OfType<ScriptNode>().Any(_remembered.Contains)
                && row.Form!.Element.DescendantsAndSelf().Any(e => (e.Name.LocalName == "calculate"
                    || (e.Name.LocalName == "event" && e.AttrOr("activity", "") is "initialize" or "ready")) && Source(e.Child("script")) != null))
                throw new FormCalcRuntimeException($"it reads '{node.Name}' in a row it has just added, before the row's own scripts have run.");
        }

        /// <summary>The object is in a row the running script added.</summary>
        public bool IsInAddedRow(ScriptNode node) => IsIn(_addedRows, node) != null;

        private static ScriptNode? IsIn(HashSet<ScriptNode> rows, ScriptNode node)
        {
            for (ScriptNode? at = node; at != null; at = at.Parent as ScriptNode)
            {
                if (rows.Contains(at))
                    return at;
            }
            return null;
        }

        private void BeginRows()
        {
            _rows.Clear();
            _rowUndo.Clear();
            _addedRows.Clear();
            _removedRows.Clear();
            _rowsAdded = 0;
        }

        private void UndoRows()
        {
            if (_rowUndo.Count == 0)
                return;
            for (var i = _rowUndo.Count - 1; i >= 0; i--)
                _rowUndo[i]();
            BeginRows();
            _named.Clear();
            _paths = null;
        }
    }
}
