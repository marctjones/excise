namespace Excise.Rendering.Images.Decoding;

/// <summary>
/// The byte budget kept image levels are counted against (#2422), in the order their
/// images were last drawn. When the kept bytes pass it, the least recently drawn
/// image's levels are dropped first; a later draw of that image builds them again
/// from its samples.
/// </summary>
/// <remarks>
/// <para><b>Locks.</b> Every call is made with the slot's own lock held (the build
/// lock <see cref="ImageLevelCache"/> takes). A trim takes another slot's lock only
/// with <see cref="Monitor.TryEnter(object)"/> and skips a slot whose build is
/// running, so two threads trimming each other's slots never wait on each other.</para>
///
/// <para><b>Lifetime.</b> A charge holds its slot weakly, so the budget never keeps a
/// stream's levels alive. A slot whose stream was collected leaves its bytes counted
/// until the next trim finds it gone.</para>
/// </remarks>
internal sealed class ImageLevelBudget(long byteBudget)
{
    private readonly object _gate = new();
    private readonly LinkedList<Charge> _byLastDraw = new(); // first = drawn most recently
    private long _byteBudget = byteBudget;
    private long _chargedBytes;

    /// <summary>One slot's kept bytes and its place in the draw order.</summary>
    internal sealed class Charge(ImageLevelCache.Slot slot, long bytes)
    {
        internal WeakReference<ImageLevelCache.Slot> Slot { get; } = new(slot);
        internal long Bytes { get; } = bytes;
        internal LinkedListNode<Charge>? Node { get; set; }
    }

    /// <summary>The bytes kept levels may hold. Lowering it trims at the next charge.</summary>
    public long ByteBudget
    {
        get { lock (_gate) return _byteBudget; }
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            lock (_gate) _byteBudget = value;
        }
    }

    /// <summary>The bytes charged now, collected slots included until a trim finds them.</summary>
    public long ChargedBytes
    {
        get { lock (_gate) return _chargedBytes; }
    }

    /// <summary>
    /// Charges <paramref name="slot"/>'s new levels as the most recently drawn, replacing
    /// its earlier charge, then drops the least recently drawn levels of other slots
    /// until the kept bytes fit. The slot just charged is never dropped, so one image
    /// larger than the budget is still kept while it is the latest drawn.
    /// </summary>
    public void Keep(ImageLevelCache.Slot slot, long bytes)
    {
        lock (_gate)
        {
            RemoveLocked(slot);
            var charge = new Charge(slot, bytes);
            charge.Node = _byLastDraw.AddFirst(charge);
            slot.Charge = charge;
            _chargedBytes += bytes;
            TrimLocked(slot);
        }
    }

    /// <summary>Marks <paramref name="slot"/>'s levels as drawn now.</summary>
    public void Touch(ImageLevelCache.Slot slot)
    {
        lock (_gate)
        {
            if (slot.Charge?.Node is not { } node || ReferenceEquals(_byLastDraw.First, node))
                return;
            _byLastDraw.Remove(node);
            _byLastDraw.AddFirst(node);
        }
    }

    /// <summary>Stops counting <paramref name="slot"/>, whose levels were dropped.</summary>
    public void Release(ImageLevelCache.Slot slot)
    {
        lock (_gate)
            RemoveLocked(slot);
    }

    private void RemoveLocked(ImageLevelCache.Slot slot)
    {
        if (slot.Charge is not { } charge)
            return;
        Unlink(charge);
        slot.Charge = null;
    }

    private void Unlink(Charge charge)
    {
        if (charge.Node == null)
            return;
        _byLastDraw.Remove(charge.Node);
        charge.Node = null;
        _chargedBytes -= charge.Bytes;
    }

    private void TrimLocked(ImageLevelCache.Slot keep)
    {
        var node = _byLastDraw.Last;
        while (_chargedBytes > _byteBudget && node != null)
        {
            var previous = node.Previous;
            var charge = node.Value;
            if (!charge.Slot.TryGetTarget(out var slot))
            {
                Unlink(charge);
            }
            else if (!ReferenceEquals(slot, keep) && Monitor.TryEnter(slot))
            {
                try
                {
                    slot.Entry = null;
                    Unlink(charge);
                    slot.Charge = null;
                }
                finally
                {
                    Monitor.Exit(slot);
                }
            }

            node = previous;
        }
    }
}
