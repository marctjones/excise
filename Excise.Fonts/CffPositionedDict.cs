using System;
using System.Collections.Generic;

namespace Excise.Core.Fonts;

/// <summary>
/// A DICT of a CFF font with the place of every operand in the font, for changing it (Technical Note #5176 §4).
/// Stricter than <see cref="CffDict"/>, which only reads: a reserved byte is refused rather than passed over.
/// </summary>
internal sealed class CffPositionedDict
{
    /// <summary>An operand's place in the font. A real number has the value 0; nothing here needs one.</summary>
    internal sealed record Operand(int Position, int Length, int Value);

    private sealed record Entry(int Operator, IReadOnlyList<Operand> Operands, int Position, int Length);

    private readonly byte[] _font;
    private readonly List<Entry> _entries = [];
    private readonly Dictionary<int, IReadOnlyList<Operand>> _byOperator = [];
    private readonly bool _endsWithOperands;

    /// <exception cref="InvalidOperationException">A reserved byte.</exception>
    internal CffPositionedDict(byte[] font, int start, int end)
    {
        _font = font;
        var operands = new List<Operand>();
        for (var at = start; at < end;)
        {
            int b = font[at];
            if (b <= 21)
            {
                var entry = b == 12 ? new Entry(1200 + font[at + 1], operands, at, 2) : new Entry(b, operands, at, 1);
                _entries.Add(entry);
                _byOperator[entry.Operator] = operands;
                operands = [];
                at += entry.Length;
                continue;
            }
            var operand = ReadOperand(at, end);
            operands.Add(operand);
            at += operand.Length;
        }
        _endsWithOperands = operands.Count > 0;
    }

    internal bool Has(int op) => _byOperator.ContainsKey(op);

    /// <summary>The operands of an operator; none when the DICT does not have it.</summary>
    internal IReadOnlyList<Operand> Operands(int op) => _byOperator.TryGetValue(op, out var operands) ? operands : [];

    /// <summary>The first operand of an operator, which is the offset for one that has an offset.</summary>
    internal Operand? First(int op) => Operands(op) is [var first, ..] ? first : null;

    /// <summary>The size and the offset of the Private DICT; null without one.</summary>
    internal (Operand Size, Operand Offset)? Private =>
        Operands(CffProgram.OpPrivate) is [var size, var offset, ..] ? (size, offset) : null;

    /// <summary>
    /// The DICT again, operator for operator: offsets named in <paramref name="offsets"/> and the Private DICT
    /// pair are written as five-byte integers, every other operand byte for byte.
    /// </summary>
    internal byte[] Encode(IReadOnlyDictionary<int, int>? offsets, (int Size, int Offset)? privateAt)
    {
        if (_endsWithOperands) throw new InvalidOperationException("CFF DICT ends with operands");
        var output = new List<byte>();
        foreach (var entry in _entries)
        {
            if (offsets != null && offsets.TryGetValue(entry.Operator, out var value))
                output.AddRange(FiveByteInteger(value));
            else if (entry.Operator == CffProgram.OpPrivate && privateAt is { } pair)
                output.AddRange([.. FiveByteInteger(pair.Size), .. FiveByteInteger(pair.Offset)]);
            else
                foreach (var operand in entry.Operands)
                    output.AddRange(_font.AsSpan(operand.Position, operand.Length));
            output.AddRange(_font.AsSpan(entry.Position, entry.Length));
        }
        return output.ToArray();
    }

    /// <summary>The integer in the longest form, whose length does not depend on the value.</summary>
    internal static byte[] FiveByteInteger(int value) =>
        [29, (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private Operand ReadOperand(int at, int end)
    {
        var d = _font;
        int b = d[at];
        switch (b)
        {
            case 28:
                return new(at, 3, (short)((d[at + 1] << 8) | d[at + 2]));
            case 29:
                return new(at, 5, (d[at + 1] << 24) | (d[at + 2] << 16) | (d[at + 3] << 8) | d[at + 4]);
            case 30:
                var last = at + 1;
                while (last < end && (d[last] & 0xF) != 0xF && (d[last] >> 4) != 0xF) last++;
                return new(at, last + 1 - at, 0);
            case >= 32 and <= 246:
                return new(at, 1, b - 139);
            case >= 247 and <= 250:
                return new(at, 2, (b - 247) * 256 + d[at + 1] + 108);
            case >= 251 and <= 254:
                return new(at, 2, -(b - 251) * 256 - d[at + 1] - 108);
            default:
                throw new InvalidOperationException($"CFF DICT byte {b}");
        }
    }
}
