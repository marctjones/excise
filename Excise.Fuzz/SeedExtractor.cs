using System.Security.Cryptography;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Writing;
using Excise.Core.Xfa;

namespace Excise.Fuzz;

/// <summary>
/// Pulls the payloads the content, image, font and xfa targets start from out of real PDFs, into
/// one directory per target (#2116).
/// </summary>
internal static class SeedExtractor
{
    public static int Run(string outDir, string[] pdfs)
    {
        int written = 0;
        foreach (var path in pdfs)
        {
            try
            {
                using var doc = PdfDocument.Open(File.ReadAllBytes(path));
                for (int p = 1; p <= Math.Min(doc.PageCount, 3); p++)
                    Write("content", doc.GetPage(p).GetContentStreamBytes(), 64 * 1024);
                if (XfaPackets.ReadPacketStreams(doc) is { Count: > 0 } packets)
                    Write("xfa", XfaXmlCarrier.Concatenate(packets), 128 * 1024);
                foreach (var number in doc.SnapshotInUseObjectNumbers().Take(4000))
                    Object(doc, number);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"skip {path}: {ex.GetType().Name}");
            }
        }
        Console.WriteLine($"{written} payloads written to {outDir}");
        return 0;

        void Object(PdfDocument doc, int number)
        {
            try
            {
                var obj = doc.GetObject(number);
                if (obj is PdfStream image && image.GetNameOrNull("Subtype") == "Image")
                {
                    if (Image(doc, image) is var (target, seed)) Write(target, seed, 64 * 1024);
                    return;
                }
                if (obj is not PdfDictionary dict) return;
                foreach (var key in new[] { "FontFile", "FontFile2", "FontFile3", "ToUnicode", "Encoding" })
                {
                    if (dict.GetOptional(key) is { } value && doc.Resolve(value) is PdfStream program)
                        Write("font", program.DecodedData, 128 * 1024);
                }
            }
            catch (Exception)
            {
                // One damaged object contributes no seed.
            }
        }

        void Write(string target, byte[] bytes, int max)
        {
            if (bytes.Length == 0 || bytes.Length > max) return;
            var dir = Path.Combine(outDir, target);
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant()), bytes);
            written++;
        }
    }

    /// <summary>The image in DrawImage's input form, for the target its last filter belongs to.</summary>
    private static (string Target, byte[] Seed)? Image(PdfDocument doc, PdfStream image)
    {
        var target = image.Filters.LastOrDefault() switch
        {
            "CCITTFaxDecode" or "CCF" => "ccitt",
            "JBIG2Decode" => "jbig2",
            "DCTDecode" or "DCT" => "dct",
            "JPXDecode" => "jpx",
            _ => "filters",
        };
        var entries = new StringBuilder();
        byte[] globals = [];
        foreach (var key in new[] { "Width", "Height", "BitsPerComponent", "ImageMask", "Decode", "ColorSpace", "Filter", "DecodeParms" })
        {
            if (image.GetOptional(key) is not { } raw) continue;
            var value = doc.Resolve(raw);
            if (key == "DecodeParms" && value is PdfDictionary parms && parms.GetOptional("JBIG2Globals") is { } g
                && doc.Resolve(g) is PdfStream globalStream)
            {
                // The payload form holds one stream; global segments decode the same in front of it.
                globals = globalStream.DecodedData;
                continue;
            }
            var text = PdfObjectWriter.Serialize(value);
            // A colour space that names other objects (an ICC profile, a tint function) cannot travel.
            if (text.Contains(" R", StringComparison.Ordinal))
                text = key == "ColorSpace" ? "/DeviceRGB" : "null";
            entries.Append('/').Append(key).Append(' ').Append(text).Append(' ');
        }
        return (target, [.. Encoding.Latin1.GetBytes(entries.ToString()), .. FuzzTargets.PayloadMark, .. globals, .. image.EncodedData]);
    }
}
