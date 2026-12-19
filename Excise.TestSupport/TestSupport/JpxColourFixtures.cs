using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Excise.TestSupport;

/// <summary>
/// Image-colour fixtures for JPX (#2279) and DCT (#2269, #2281): one flat codestream
/// wrapped by hand in any JP2 header, a one-image PDF page in any colour space, and the
/// linear-TRC sRGB-primaries ICC profile the reference values were measured with
/// (mutool, pdftocairo, Ghostscript, PDFium, PDFBox; recorded in the image-colour design
/// note for #2279).
/// </summary>
internal static class JpxColourFixtures
{
    /// <summary>
    /// 16 x 16 flat RGB (200, 100, 50), written by opj_compress 2.5.4 (lossless, RCT,
    /// 2 resolutions), no JP2 header.
    /// </summary>
    public const string FlatRgbCodestreamBase64 =
        "/0//UQAvAAAAAAAQAAAAEAAAAAAAAAAAAAAAEAAAABAAAAAAAAAAAAADBwEBBwEBBwEB/1IADAAAAAEBAQQEAAH/XAAHQEBISFD/ZAAlAAFDcmVhdGVkIGJ5IE9wZW5KUEVHIHZlcnNpb24gMi41LjT/kAAKAAAAAABDAAH/k8PnChFQVKNvx9QkEVBUr/yQiAAAABhIRZhAwkJfz7RIFABcr/yQiAAAABhIRZhAwkJfgICA/9k=";

    /// <summary>16 x 16 flat grey 200, opj_compress 2.5.4 (lossless, 2 resolutions), no JP2 header.</summary>
    public const string FlatGreyCodestreamBase64 =
        "/0//UQApAAAAAAAQAAAAEAAAAAAAAAAAAAAAEAAAABAAAAAAAAAAAAABBwEB/1IADAAAAAEAAQQEAAH/XAAHQEBISFD/ZAAlAAFDcmVhdGVkIGJ5IE9wZW5KUEVHIHZlcnNpb24gMi41LjT/kAAKAAAAAAAkAAH/k8+0SBQAXKNlXbAAAwkI1QoYSEv/f4D/2Q==";

    /// <summary>16 x 16 flat RGBA (200, 100, 50, 77), opj_compress 2.5.4 (lossless, 2 resolutions), no JP2 header.</summary>
    public const string FlatRgbaCodestreamBase64 =
        "/0//UQAyAAAAAAAQAAAAEAAAAAAAAAAAAAAAEAAAABAAAAAAAAAAAAAEBwEBBwEBBwEBBwEB/1IADAAAAAEBAQQEAAH/XAAHQEBISFD/ZAAlAAFDcmVhdGVkIGJ5IE9wZW5KUEVHIHZlcnNpb24gMi41LjT/kAAKAAAAAABUAAH/k8PnChFQVKNvx9QkEVBUr/yQiAAAABhIRZhAwkJfz7RIFABcr/yQiAAAABhIRZhAwkJfx9QaEVBUr/yQiAAAABhIS4CAgID/2Q==";

    /// <summary>16 x 16 flat CMYK (51, 26, 153, 26), opj_compress 2.5.4 (lossless, 2 resolutions), no JP2 header.</summary>
    public const string FlatCmykCodestreamBase64 =
        "/0//UQAyAAAAAAAQAAAAEAAAAAAAAAAAAAAAEAAAABAAAAAAAAAAAAAEBwEBBwEBBwEBBwEB/1IADAAAAAEBAQQEAAH/XAAHQEBISFD/ZAAlAAFDcmVhdGVkIGJ5IE9wZW5KUEVHIHZlcnNpb24gMi41LjT/kAAKAAAAAABIAAH/k8+0FBFQVKNvz7QUFABcr4fD5xoUAFyv/JCIAAAAGEhHz7RMEVBUr/yQiAAAABhIS7r1gAYSEYCAgID/2Q==";

    public const int Size = 16;

    public static byte[] FlatRgbCodestream() => Convert.FromBase64String(FlatRgbCodestreamBase64);

    /// <summary>A <c>colr</c> payload for method 1 (enumerated), with optional parameters.</summary>
    public static byte[] Enumerated(int enumCs, params uint[] parameters)
        => [1, 0, 0, .. U32((uint)enumCs), .. parameters.SelectMany(U32)];

    /// <summary>A <c>colr</c> payload for method 2 (restricted ICC).</summary>
    public static byte[] RestrictedIcc(byte[] profile) => [2, 0, 1, .. profile];

    /// <summary>CIELab parameters RL OL RA OA RB OB IL as Altona writes them (a = s - 128), illuminant D50.</summary>
    public static readonly uint[] LabRangeLikePdf = [100, 0, 255, 128, 255, 128, 0x00443530];

    /// <summary>
    /// JP2 signature, ftyp, jp2h (ihdr, one colr box per payload, then the extra header
    /// boxes as given), jp2c.
    /// </summary>
    public static byte[] Jp2(byte[] codestream, int components, IEnumerable<byte[]> colrPayloads, params byte[][] extraHeaderBoxes)
    {
        using var output = new MemoryStream();
        output.Write([0x00, 0x00, 0x00, 0x0C, (byte)'j', (byte)'P', 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A]);
        output.Write(Box("ftyp", [.. Ascii("jp2 "), 0, 0, 0, 0, .. Ascii("jp2 ")]));
        var header = new List<byte>(Box("ihdr", [.. U32(Size), .. U32(Size), 0, (byte)components, 7, 7, 0, 0]));
        foreach (var colr in colrPayloads)
            header.AddRange(Box("colr", colr));
        foreach (var box in extraHeaderBoxes)
            header.AddRange(box);
        output.Write(Box("jp2h", header.ToArray()));
        output.Write(Box("jp2c", codestream));
        return output.ToArray();
    }

    public static byte[] Box(string type, byte[] payload) => [.. U32((uint)(8 + payload.Length)), .. Ascii(type), .. payload];

    /// <summary>A <c>cdef</c> box from (channel, type, association) triples.</summary>
    public static byte[] Cdef(params (int Channel, int Type, int Association)[] entries)
        => Box("cdef", [.. U16(entries.Length), .. entries.SelectMany(e => U16(e.Channel).Concat(U16(e.Type)).Concat(U16(e.Association)))]);

    /// <summary>
    /// A 100 x 100 pt page with the image drawn over (10,10)-(90,90). <paramref name="colorSpace"/>
    /// is the image's <c>/ColorSpace</c> value, or null for none; it may refer to
    /// <paramref name="extraObjects"/>, which become objects 6, 7, ... as (dictionary, stream data or null).
    /// </summary>
    public static byte[] Pdf(byte[] image, string filter, string? colorSpace, string extraImageEntries = "",
        params (string Dictionary, byte[]? Data)[] extraObjects)
    {
        var content = Ascii("q 80 0 0 80 10 10 cm /Im0 Do Q");
        var colorSpaceEntry = colorSpace == null ? "" : $"/ColorSpace {colorSpace} ";
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] " +
                  "/Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>"),
            Stream($"<< /Length {content.Length} >>", content),
            Stream($"<< /Type /XObject /Subtype /Image /Width {Size} /Height {Size} /BitsPerComponent 8 " +
                   $"{colorSpaceEntry}{extraImageEntries} /Filter /{filter} /Length {image.Length} >>", image),
        };
        foreach (var (dictionary, data) in extraObjects)
            objects.Add(data == null ? Ascii(dictionary) : Stream(dictionary.Replace("%LENGTH%", data.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)), data));

        using var output = new MemoryStream();
        output.Write(Ascii("%PDF-1.7\n"));
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            output.Write(Ascii($"{i + 1} 0 obj\n"));
            output.Write(objects[i]);
            output.Write(Ascii("\nendobj\n"));
        }

        var xref = output.Position;
        output.Write(Ascii($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
            output.Write(Ascii($"{offset:D10} 00000 n \n"));
        output.Write(Ascii($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        return output.ToArray();

        static byte[] Stream(string dictionary, byte[] data)
            => [.. Ascii(dictionary + "\nstream\n"), .. data, .. Ascii("\nendstream")];
    }

    /// <summary>
    /// ICC v2 display profile: rXYZ/gXYZ/bXYZ (the sRGB primaries adapted to D50) and
    /// identity curv TRCs, so a sample s means linear light s. The #2279 repro profile.
    /// </summary>
    public static byte[] LinearSrgbPrimariesProfile()
    {
        var tags = new List<(string Signature, byte[] Data)>
        {
            ("rXYZ", Xyz(0.4360747, 0.2225045, 0.0139322)),
            ("gXYZ", Xyz(0.3850649, 0.7168786, 0.0971045)),
            ("bXYZ", Xyz(0.1430804, 0.0606936, 0.7139721)),
            ("wtpt", Xyz(0.9642, 1.0, 0.8249)),
            ("rTRC", IdentityCurve()),
            ("gTRC", IdentityCurve()),
            ("bTRC", IdentityCurve()),
        };

        var tableEnd = 132 + (tags.Count * 12);
        var size = tableEnd + tags.Sum(t => t.Data.Length);
        var profile = new byte[size];
        WriteU32(profile, 0, (uint)size);
        WriteAscii(profile, 4, "none");
        profile[8] = 2; // version 2.0
        WriteAscii(profile, 12, "mntr");
        WriteAscii(profile, 16, "RGB ");
        WriteAscii(profile, 20, "XYZ ");
        WriteAscii(profile, 36, "acsp");
        WriteU32(profile, 68, S15(0.9642));
        WriteU32(profile, 72, S15(1.0));
        WriteU32(profile, 76, S15(0.8249));
        WriteU32(profile, 128, (uint)tags.Count);
        var offset = tableEnd;
        for (var i = 0; i < tags.Count; i++)
        {
            WriteAscii(profile, 132 + (i * 12), tags[i].Signature);
            WriteU32(profile, 136 + (i * 12), (uint)offset);
            WriteU32(profile, 140 + (i * 12), (uint)tags[i].Data.Length);
            tags[i].Data.CopyTo(profile, offset);
            offset += tags[i].Data.Length;
        }

        return profile;

        static byte[] Xyz(double x, double y, double z)
        {
            var tag = new byte[20];
            WriteAscii(tag, 0, "XYZ ");
            WriteU32(tag, 8, S15(x));
            WriteU32(tag, 12, S15(y));
            WriteU32(tag, 16, S15(z));
            return tag;
        }

        // ICC.1 curveType with count 0: the identity response.
        static byte[] IdentityCurve()
        {
            var tag = new byte[12];
            WriteAscii(tag, 0, "curv");
            return tag;
        }

        static uint S15(double value) => (uint)(int)Math.Round(value * 65536);

        static void WriteU32(byte[] buffer, int at, uint value) => U32(value).CopyTo(buffer, at);

        static void WriteAscii(byte[] buffer, int at, string text) => Ascii(text).CopyTo(buffer, at);
    }

    private static byte[] U32(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static byte[] U16(int value) => [(byte)(value >> 8), (byte)value];

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
}
