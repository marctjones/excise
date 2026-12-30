using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Tests.Parsing;
using Excise.Formats.Ofd;
using Excise.Formats.Shared;
using Excise.Formats.Xps;

namespace Excise.Fuzz;

/// <summary>
/// Files that are zip packages (#3020). The input is their parts, each after a line with <c>\x01</c> and its name,
/// because a change to the zip file itself would only be refused by its checksums.
/// </summary>
internal static partial class FuzzTargets
{
    private const int LargestSeed = 96 * 1024, LargestSeedPart = 24 * 1024;

    // A small file may ask for a lot of work by using one part again and again, which the product allows up to its
    // limits. Lower ones keep that from looking like a hang.
    private static readonly PackageLimits Limits = new()
    {
        TotalBytes = 64 << 20, XmlCharacters = 4 << 20, Pages = 20, Elements = 200_000, ContentCharacters = 16 << 20,
    };

    private static readonly string PackagePath = Path.Combine(Path.GetTempPath(), $"excise-fuzz-{Environment.ProcessId}.zip");

    private static void XpsPackage(byte[] data) => Convert(data, path => XpsConverter.ToDocument(path, limits: Limits));

    private static void OfdPackage(byte[] data) => Convert(data, path => OfdConverter.ToDocument(path, limits: Limits));

    private static void Convert(byte[] data, Func<string, PdfDocument> convert)
    {
        try
        {
            Pack(data);
            using var document = convert(PackagePath);
            _ = document.PageCount;
        }
        catch (InvalidDataException ex) when (ex.InnerException is { } inner && !AdversarialInputContract.IsGraceful(inner)
            && inner.GetType().Namespace?.StartsWith("Excise.", StringComparison.Ordinal) != true)
        {
            // The reader turns every fault into a message. One that it didn't raise itself still costs the whole
            // file, so it counts.
            ExceptionDispatchInfo.Throw(inner);
        }
        finally
        {
            File.Delete(PackagePath);
        }
    }

    private static void Pack(byte[] data)
    {
        using var zip = ZipFile.Open(PackagePath, ZipArchiveMode.Create);
        for (var rest = data.AsSpan(); !rest.IsEmpty;)
        {
            var next = rest[1..].IndexOf("\n\x01"u8);
            var part = next < 0 ? rest : rest[..(next + 1)];
            rest = next < 0 ? [] : rest[(next + 2)..];
            var name = part.IndexOf((byte)'\n');
            if (part[0] != 1 || name is < 2 or > 200)
                continue;
            using var stream = zip.CreateEntry(Encoding.UTF8.GetString(part[1..name]), CompressionLevel.NoCompression).Open();
            stream.Write(part[(name + 1)..]);
        }
    }

    /// <summary>Write inputs from real packages. Large parts, mostly fonts and pictures, are left out.</summary>
    public static int Unpack(string folder, string[] files)
    {
        Directory.CreateDirectory(folder);
        var count = 0;
        foreach (var file in files)
        {
            try
            {
                using var zip = ZipFile.OpenRead(file);
                using var seed = new MemoryStream();
                foreach (var entry in zip.Entries.Where(e => e.Length is > 0 and <= LargestSeedPart))
                {
                    seed.Write(Encoding.UTF8.GetBytes($"{(seed.Length == 0 ? "" : "\n")}\x01{entry.FullName}\n"));
                    using var part = entry.Open();
                    part.CopyTo(seed);
                }
                if (seed.Length is 0 or > LargestSeed)
                    continue;
                File.WriteAllBytes(Path.Combine(folder, System.Convert.ToHexStringLower(SHA256.HashData(seed.ToArray()))[..16]), seed.ToArray());
                count++;
            }
            catch (InvalidDataException)
            {
                // Not a zip package, as encrypted XPS files are.
            }
        }
        Console.WriteLine($"{count} packages unpacked of {files.Length}");
        return 0;
    }
}
