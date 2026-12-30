namespace Excise.Core.Safety;

/// <summary>Looks before the start and after the end of the PDF, where a second file can hide.</summary>
internal static class FileEndsCheck
{
    /// <summary>Readers look for the header in the first 1024 bytes.</summary>
    private const int HeadLength = 1024;

    /// <summary>How far back from the end the last <c>%%EOF</c> is looked for.</summary>
    private const int TailLength = 4 * 1024 * 1024;

    private static readonly (byte[] Start, string Name)[] Programs =
    [
        ([(byte)'M', (byte)'Z'], "EXE"),
        ([0x7F, (byte)'E', (byte)'L', (byte)'F'], "ELF"),
        ([0xCF, 0xFA, 0xED, 0xFE], "Mach-O"),
        ([0xCA, 0xFE, 0xBA, 0xBE], "Mach-O"),
        ([(byte)'P', (byte)'K', 3, 4], "ZIP"),
        ([(byte)'R', (byte)'a', (byte)'r', (byte)'!', 0x1A, 7], "RAR"),
        ([(byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C], "7z"),
    ];

    /// <summary>Reads the two ends of <paramref name="file"/>; its position afterwards is undefined.</summary>
    public static void Run(Stream file, SafetyFindings findings)
    {
        if (!file.CanSeek)
            return;
        var head = Read(file, 0, HeadLength);
        // Only what comes before the header: the binary comment after it may hold any bytes.
        if (head.AsSpan().IndexOf("%PDF-"u8) != 0 && KindOf(head) is { } first)
            findings.Add(SafetyFindingKind.BeginsAsAnotherFile, first);

        var tail = Read(file, Math.Max(0, file.Length - TailLength), TailLength);
        var end = tail.AsSpan().LastIndexOf("%%EOF"u8);
        if (end < 0)
            return;
        var after = tail.AsSpan(end + "%%EOF"u8.Length).TrimStart(" \t\r\n\f\0"u8);
        if (after.IsEmpty)
            return;
        if (KindOf(after) is { } second)
            findings.Add(SafetyFindingKind.AnotherFileAfterEnd, second);
        else if (after.TrimEnd(" \t\r\n\f\0"u8) is { Length: > 0 } rest)
            findings.Add(SafetyFindingKind.DataAfterEnd, count: rest.Length);
    }

    private static string? KindOf(ReadOnlySpan<byte> data)
    {
        foreach (var (start, name) in Programs)
            if (data.StartsWith(start))
                return name;
        return null;
    }

    private static byte[] Read(Stream file, long position, int most)
    {
        file.Position = position;
        var buffer = new byte[(int)Math.Min(most, file.Length - position)];
        var read = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return read == buffer.Length ? buffer : buffer[..read];
    }
}
