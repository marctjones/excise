using Excise.Core.Primitives;
using System.Collections.Generic;

namespace Excise.Core.Document;

/// <summary>
/// Cycle and depth guard for the optional-content visibility walk (#2262). A
/// malformed OCMD can name itself through <c>/VE</c>, an array, or a nested
/// <c>/OC</c> wrapper; unguarded, the recursion overflows the stack, which .NET
/// cannot catch. Objects on the walk's current path are tracked by object
/// number, so a shared (non-cyclic) OCG reached twice is fine. A caller that
/// gets <c>false</c> from <see cref="TryEnter"/> treats the node as visible, the
/// same as an unresolvable reference. Shared by the Core and renderer copies of
/// the visibility rule (#336).
/// </summary>
internal sealed class OptionalContentWalkGuard
{
    /// <summary>Deepest nesting honoured; real files nest a handful of levels.</summary>
    public const int MaxDepth = 32;

    private readonly HashSet<(int, int)> _active = new();
    private readonly Stack<(int, int)?> _path = new();

    /// <summary>Key of an indirect object: the reference itself, or a dictionary's own number.</summary>
    private static (int, int)? KeyOf(PdfObject? obj) => obj switch
    {
        PdfReference r => (r.ObjectNum, r.Generation),
        PdfDictionary { ObjectNumber: { } n } d => (n, d.GenerationNumber ?? 0),
        _ => null,
    };

    /// <summary>Enters a node; <c>false</c> means a cycle or the depth cap, so do not recurse.</summary>
    public bool TryEnter(PdfObject? node)
    {
        if (_path.Count >= MaxDepth)
            return false;

        var key = KeyOf(node);
        if (key.HasValue && !_active.Add(key.Value))
            return false;

        _path.Push(key);
        return true;
    }

    public void Exit()
    {
        if (_path.Pop() is { } key)
            _active.Remove(key);
    }
}
