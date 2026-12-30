using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Excise.Core.Fonts;

/// <summary>Reads the DICT data of a CFF font (Technical Note #5176 §4): operands, each group followed by its operator.</summary>
internal static class CffDict
{
    /// <summary>An operator with its operands, and where they are in the DICT's bytes.</summary>
    /// <param name="Operator">Two-byte operators are 1200 + the second byte.</param>
    /// <param name="Operands">In the order written. A real number that is not well formed reads as 0.</param>
    /// <param name="Start">Where the first operand starts.</param>
    /// <param name="OperatorStart">Where the operator starts, after the operands.</param>
    /// <param name="End">The first byte after the operator.</param>
    internal readonly record struct Entry(int Operator, IReadOnlyList<double> Operands, int Start, int OperatorStart, int End);

    /// <summary>The operands by operator. The last one counts when an operator comes twice.</summary>
    /// <exception cref="IndexOutOfRangeException">An operand runs past the end.</exception>
    internal static Dictionary<int, IReadOnlyList<double>> Read(byte[] dict)
    {
        var byOperator = new Dictionary<int, IReadOnlyList<double>>();
        foreach (var entry in Entries(dict))
            byOperator[entry.Operator] = entry.Operands;
        return byOperator;
    }

    /// <summary>The entries in the order written. Operands that no operator follows are left out.</summary>
    /// <exception cref="IndexOutOfRangeException">An operand runs past the end.</exception>
    internal static IEnumerable<Entry> Entries(byte[] dict)
    {
        var operands = new List<double>();
        var start = 0;
        for (var at = 0; at < dict.Length;)
        {
            if (dict[at] > 21)
            {
                if (Operand(dict, ref at) is { } value)
                    operands.Add(value);
                continue;
            }
            var operatorStart = at;
            int op = dict[at++];
            if (op == 12 && at < dict.Length)
                op = 1200 + dict[at++];
            yield return new Entry(op, operands, start, operatorStart, at);
            operands = [];
            start = at;
        }
    }

    /// <summary>The operand at <paramref name="at"/>, which moves past it; null for a reserved byte.</summary>
    private static double? Operand(byte[] dict, ref int at)
    {
        int first = dict[at++];
        switch (first)
        {
            case 28:
                at += 2;
                return (short)((dict[at - 2] << 8) | dict[at - 1]);
            case 29:
                at += 4;
                return (dict[at - 4] << 24) | (dict[at - 3] << 16) | (dict[at - 2] << 8) | dict[at - 1];
            case 30:
                return Real(dict, ref at);
            case >= 32 and <= 246:
                return first - 139;
            case >= 247 and <= 250:
                return (first - 247) * 256 + dict[at++] + 108;
            case >= 251 and <= 254:
                return -(first - 251) * 256 - dict[at++] - 108;
            default:
                return null;
        }
    }

    /// <summary>A real is written in half bytes, one for each character, and ends with the first one that is 0xF.</summary>
    private static double Real(byte[] dict, ref int at)
    {
        string[] characters = ["0", "1", "2", "3", "4", "5", "6", "7", "8", "9", ".", "E", "E-", "", "-"];
        var written = new StringBuilder();
        while (at < dict.Length)
        {
            var pair = dict[at++];
            if (pair >> 4 == 0x0F)
                break;
            written.Append(characters[pair >> 4]);
            if ((pair & 0x0F) == 0x0F)
                break;
            written.Append(characters[pair & 0x0F]);
        }
        return double.TryParse(written.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? value : 0;
    }
}
