using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Excise.Rendering.Tests.Differential.Conformance.Pdf20;

/// <summary>
/// The embedded programs a few conformance fixtures need, written byte by byte
/// for the same reason <see cref="Pdf20Fixture"/> writes the PDF (#1709): a
/// tracked third-party file brings a licence question, and a program written
/// by excise's own code could share its bugs. Each is the smallest thing the
/// references accept, checked against mutool and pdftocairo on 2026-12-19.
/// </summary>
internal static class Pdf20Programs
{
    // ── ICC: an RGB matrix/TRC display profile (ICC.1:2001-04, v2.1) ─────

    /// <summary>
    /// An RGB profile whose red and blue colorants are swapped relative to
    /// sRGB, with linear (gamma 1) tone curves. 0.9 0.1 0.1 in it is mostly
    /// blue, where the DeviceRGB alternate draws mostly red, so a renderer
    /// that falls back to the alternate is caught. The colorants are sRGB's,
    /// adapted to the D50 PCS.
    /// </summary>
    public static byte[] SwappedPrimariesRgbProfile()
    {
        var red = (0.4361, 0.2225, 0.0139);
        var green = (0.3851, 0.7169, 0.0971);
        var blue = (0.1431, 0.0606, 0.7141);
        var d50 = (0.9642, 1.0, 0.8249);
        byte[] curve = [.. Ascii("curv"), 0, 0, 0, 0, .. U32(1), .. U16(0x0100)]; // gamma 1.0, u8Fixed8
        var tags = new (string Sig, byte[] Data)[]
        {
            ("desc", TextDescription("excise swapped primaries")),
            ("cprt", [.. Ascii("text"), 0, 0, 0, 0, .. Ascii("public domain"), 0]),
            ("wtpt", Xyz(d50)),
            ("rXYZ", Xyz(blue)),
            ("gXYZ", Xyz(green)),
            ("bXYZ", Xyz(red)),
            ("rTRC", curve), ("gTRC", curve), ("bTRC", curve),
        };

        int dataStart = 128 + 4 + 12 * tags.Length;
        var table = new List<byte>(U32((uint)tags.Length));
        var data = new List<byte>();
        foreach (var (sig, bytes) in tags)
        {
            while ((dataStart + data.Count) % 4 != 0) data.Add(0);   // tag data is 4-byte aligned
            table.AddRange(Ascii(sig));
            table.AddRange(U32((uint)(dataStart + data.Count)));
            table.AddRange(U32((uint)bytes.Length));
            data.AddRange(bytes);
        }
        while (data.Count % 4 != 0) data.Add(0);

        int size = 128 + table.Count + data.Count;
        var header = new List<byte>(128);
        header.AddRange(U32((uint)size));
        header.AddRange(new byte[4]);                    // preferred CMM
        header.AddRange(new byte[] { 2, 0x10, 0, 0 });   // version 2.1
        header.AddRange(Ascii("mntr"));                  // display device class
        header.AddRange(Ascii("RGB "));
        header.AddRange(Ascii("XYZ "));                  // PCS
        header.AddRange(new byte[12]);                   // date
        header.AddRange(Ascii("acsp"));
        header.AddRange(new byte[4 + 4 + 4 + 4 + 8 + 4]); // platform, flags, manufacturer, model, attributes, intent
        header.AddRange(Xyz(d50).Skip(8));               // PCS illuminant
        header.AddRange(new byte[4 + 16 + 28]);          // creator, id, reserved
        if (header.Count != 128) throw new InvalidOperationException("ICC header is not 128 bytes");
        return [.. header, .. table, .. data];
    }

    private static byte[] TextDescription(string text)
    {
        var ascii = Ascii(text + "\0");
        // textDescriptionType: ASCII, then empty Unicode and ScriptCode parts.
        return [.. Ascii("desc"), 0, 0, 0, 0, .. U32((uint)ascii.Length), .. ascii,
                .. new byte[4 + 4], .. new byte[2 + 1], .. new byte[67]];
    }

    private static byte[] Xyz((double X, double Y, double Z) v) =>
        [.. Ascii("XYZ "), 0, 0, 0, 0, .. S15Fixed16(v.X), .. S15Fixed16(v.Y), .. S15Fixed16(v.Z)];

    private static byte[] S15Fixed16(double v) => U32(unchecked((uint)(int)Math.Round(v * 65536)));

    // ── Type 1: an eexec-encrypted font program (Adobe Type 1 Font Format) ─

    /// <summary>
    /// A Type 1 font program, split as a <c>/FontFile</c> stream wants it:
    /// the cleartext part (<c>/Length1</c>), the eexec-encrypted part
    /// (<c>/Length2</c>) and the zeros-and-cleartomark trailer
    /// (<c>/Length3</c>). Code 72 maps to a glyph named H that is no letter:
    /// a 800-unit square, 1000 wide, with a notch cut from its top edge, so a
    /// renderer drawing a substitute font's H is caught.
    /// </summary>
    public static (byte[] Clear, byte[] Encrypted, byte[] Trailer) Type1Program(string fontName)
    {
        var clear = Ascii(
            $"%!PS-AdobeFont-1.0: {fontName} 001.000\n11 dict begin\n" +
            $"/FontInfo 1 dict dup begin /FullName ({fontName}) readonly def end readonly def\n" +
            $"/FontName /{fontName} def\n/PaintType 0 def\n/FontType 1 def\n" +
            "/FontMatrix [0.001 0 0 0.001 0 0] readonly def\n" +
            "/Encoding 256 array 0 1 255 {1 index exch /.notdef put} for dup 72 /H put readonly def\n" +
            "/FontBBox {0 0 1000 1000} readonly def\ncurrentdict end\ncurrentfile eexec\n");

        var notdef = CharString(Cmd(Hsbw, 0, 500), Cmd(EndChar));
        var h = CharString(Cmd(Hsbw, 0, 1000), Cmd(RMoveTo, 100, 0),
            Cmd(RLineTo, 800, 0), Cmd(RLineTo, 0, 800), Cmd(RLineTo, -300, 0), Cmd(RLineTo, 0, -400),
            Cmd(RLineTo, -200, 0), Cmd(RLineTo, 0, 400), Cmd(RLineTo, -300, 0),
            Cmd(ClosePath), Cmd(EndChar));

        var priv = new List<byte>(Ascii(
            "dup /Private 8 dict dup begin\n/RD{string currentfile exch readstring pop}executeonly def\n" +
            "/ND{noaccess def}executeonly def\n/NP{noaccess put}executeonly def\n/BlueValues [] ND\n" +
            "/MinFeature{16 16}ND\n/password 5839 def\n/lenIV 4 def\n/Subrs 0 array ND\n" +
            "2 index /CharStrings 2 dict dup begin\n"));
        foreach (var (name, glyph) in new[] { (".notdef", notdef), ("H", h) })
        {
            var encrypted = Encrypt(glyph, CharStringKey);
            priv.AddRange(Ascii($"/{name} {encrypted.Length} RD "));
            priv.AddRange(encrypted);
            priv.AddRange(Ascii(" ND\n"));
        }
        priv.AddRange(Ascii("end\nend\nreadonly put\nnoaccess put\ndup /FontName get exch definefont pop\n" +
                            "mark currentfile closefile\n"));

        var trailer = Ascii(string.Concat(Enumerable.Repeat(new string('0', 64) + "\n", 8)) + "cleartomark\n");
        return (clear, Encrypt([.. priv], EexecKey), trailer);
    }

    private const ushort EexecKey = 55665, CharStringKey = 4330;
    private const byte Hsbw = 13, RMoveTo = 21, RLineTo = 5, ClosePath = 9, EndChar = 14;

    /// <summary>One charstring command and its operands, in Type 1 order.</summary>
    private static (byte Command, int[] Operands) Cmd(byte command, params int[] operands) => (command, operands);

    /// <summary>Encodes the commands as a Type 1 charstring (number encoding
    /// of the Type 1 Font Format, §6.2), before charstring encryption.</summary>
    private static byte[] CharString(params (byte Command, int[] Operands)[] commands)
    {
        var bytes = new List<byte>();
        foreach (var (command, operands) in commands)
        {
            foreach (int operand in operands)
            {
                int v = operand;
                if (v is >= -107 and <= 107) bytes.Add((byte)(v + 139));
                else if (v is >= 108 and <= 1131) { v -= 108; bytes.Add((byte)(v / 256 + 247)); bytes.Add((byte)(v % 256)); }
                else if (v is >= -1131 and <= -108) { v = -v - 108; bytes.Add((byte)(v / 256 + 251)); bytes.Add((byte)(v % 256)); }
                else { bytes.Add(255); bytes.AddRange(U32(unchecked((uint)v))); }
            }
            bytes.Add(command);
        }
        return [.. bytes];
    }

    /// <summary>Type 1 encryption (eexec or charstring), with the four
    /// leading bytes lenIV asks for.</summary>
    private static byte[] Encrypt(byte[] plain, ushort key)
    {
        const ushort c1 = 52845, c2 = 22719;
        ushort r = key;
        var cipher = new byte[4 + plain.Length];
        for (int i = 0; i < cipher.Length; i++)
        {
            byte p = i < 4 ? (byte)0 : plain[i - 4];
            byte c = (byte)(p ^ (r >> 8));
            cipher[i] = c;
            r = (ushort)((c + r) * c1 + c2);
        }
        return cipher;
    }

    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);
    private static byte[] U32(uint v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
    private static byte[] U16(ushort v) => [(byte)(v >> 8), (byte)v];
}
