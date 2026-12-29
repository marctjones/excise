using System.Globalization;
using Excise.Core.Encryption;

namespace Excise.Cli.Commands;

/// <summary>What <c>excise encrypt --permissions</c> accepts: names of what the copy allows, or the raw <c>/P</c> number.</summary>
internal static class PermissionList
{
    /// <summary>The bits of <c>/P</c>, counted from 1, that each name allows (ISO 32000-2 Table 22).</summary>
    private static readonly (string Name, int[] Bits)[] Names =
    [
        ("print", [3, 12]),
        ("print-low-quality", [3]),
        ("copy", [5]),
        ("modify", [4]),
        ("annotate", [6]),
        ("fill-forms", [9]),
        ("assemble", [11]),
    ];

    internal const int Everything = -4;

    internal static string NameList => string.Join(", ", Names.Select(n => n.Name));

    /// <summary>Read "all", "none", names with commas between them, or a 32-bit number, signed or unsigned.</summary>
    internal static bool TryParse(string text, out int permissions, out string? error)
    {
        permissions = Everything;
        error = null;
        var value = text.Trim();
        if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
        {
            if (number is < int.MinValue or > uint.MaxValue)
            {
                error = $"{value} does not fit in 32 bits";
                return false;
            }
            permissions = unchecked((int)number);
            return true;
        }

        if (value.Equals("all", StringComparison.OrdinalIgnoreCase))
            return true;

        // From "everything" with each named bit cleared: the reserved bits and bit 10 stay set, as a writer must leave them.
        var bits = unchecked((uint)Everything);
        foreach (var bit in Names.SelectMany(n => n.Bits))
            bits &= ~Mask(bit);
        if (!value.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var part in value.Split(',', StringSplitOptions.TrimEntries))
            {
                var allowed = Names.FirstOrDefault(n => n.Name.Equals(part, StringComparison.OrdinalIgnoreCase)).Bits;
                if (allowed is null)
                {
                    error = $"'{part}' is not one of {NameList}, or all or none alone";
                    return false;
                }
                foreach (var bit in allowed)
                    bits |= Mask(bit);
            }
        }

        permissions = unchecked((int)bits);
        return true;
    }

    /// <summary>Whether <paramref name="permissions"/> forbids anything that a name here can allow.</summary>
    internal static bool Restricts(int permissions) =>
        Names.SelectMany(n => n.Bits).Any(bit => (unchecked((uint)permissions) & Mask(bit)) == 0);

    private static uint Mask(int bit) => 1u << (bit - 1);
}
