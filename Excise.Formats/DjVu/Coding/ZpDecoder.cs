using System.Numerics;

namespace Excise.Formats.DjVu.Coding;

/// <summary>
/// The Z'-Coder (appendix 3 of the DjVu 3 reference): an adaptive binary arithmetic decoder.
/// A context is one byte, the index of its state in <see cref="ZpStates"/>; it starts at 0.
/// </summary>
internal sealed class ZpDecoder
{
    private readonly byte[] _data;
    private readonly int _end;
    private int _next;

    // The A and C registers of the reference. C is kept with extra bits below it, so that input is
    // read in whole bytes: _code holds C in its top bits and _spare counts the bits below them.
    private uint _low;
    private ulong _code;
    private int _spare;

    public ZpDecoder(ReadOnlyMemory<byte> data)
    {
        if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(data, out var segment))
        {
            _data = segment.Array!;
            _next = segment.Offset;
            _end = segment.Offset + segment.Count;
        }
        else
        {
            _data = data.ToArray();
            _end = _data.Length;
        }
        _spare = -16;
        Fill();
    }

    /// <summary>The decoder needed far more input than there is, so the data is cut off or damaged.</summary>
    public bool RanOut => _next - (_spare >> 3) > (long)_end + DjVuLimits.BytesPastEnd;

    /// <summary>Decodes one decision with an adaptive context.</summary>
    public int Decode(ref byte context)
    {
        var state = context;
        var split = _low + ZpStates.Delta[state];
        var code = (uint)(_code >> _spare);
        // Below 0x8000 the interval needs neither the limit of line 3 nor renormalising.
        if (split < 0x8000 && code >= split)
        {
            _low = split;
            return state & 1;
        }

        split = Math.Min(split, 0x6000 + ((split + _low) >> 2));
        if (code >= split)
        {
            if (_low >= ZpStates.Theta[state])
                context = ZpStates.AfterLikely[state];
            _low = split;
            Renormalize();
            return state & 1;
        }

        context = ZpStates.AfterUnlikely[state];
        TakeUpper(split);
        return (state & 1) ^ 1;
    }

    /// <summary>Decodes one decision without a context, as the color layers have them.</summary>
    public int DecodeRaw() => DecodeAt(0x8000 + ((3 * _low) >> 3));

    /// <summary>Decodes one decision without a context, as compressed text has them: with even odds.</summary>
    public int DecodeEven() => DecodeAt(0x8000 + (_low >> 1));

    private int DecodeAt(uint split)
    {
        if ((uint)(_code >> _spare) >= split)
        {
            _low = split;
            Renormalize();
            return 0;
        }
        TakeUpper(split);
        return 1;
    }

    private void TakeUpper(uint split)
    {
        _low += 0x10000 - split;
        _code += (ulong)(0x10000 - split) << _spare;
        Renormalize();
    }

    private void Renormalize()
    {
        // Each step doubles both registers and drops the top bit, for as long as A's top bit is set.
        var shift = BitOperations.LeadingZeroCount(~(_low << 16));
        _low = (_low << shift) & 0xFFFF;
        _spare -= shift;
        if (_spare < 0)
            Fill();
        _code &= (1UL << (_spare + 16)) - 1;
    }

    private void Fill()
    {
        while (_spare <= 32)
        {
            _code = (_code << 8) | (_next < _end ? _data[_next] : 0xFFu);
            _next++;
            _spare += 8;
        }
    }
}
