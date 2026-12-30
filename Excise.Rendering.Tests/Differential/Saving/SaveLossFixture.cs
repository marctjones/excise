using System.Globalization;
using System.IO.Compression;
using System.Text;
using Excise.TestSupport;

namespace Excise.Rendering.Tests.Differential.Saving;

/// <summary>
/// A PDF with one page for each way a picture is stored, and pages for the other things a PDF keeps in
/// streams of their own: fonts, colour profiles, functions, patterns, masks, annotations, media,
/// attachments, metadata and forms. Every picture is the same dark letter F, so a reader that cannot
/// decode one shows it.
/// </summary>
internal sealed class SaveLossFixture
{
    // The F on a 32 x 32 grid, encoded by tools other than Excise: tiffcp (libtiff) for CCITT, cjpeg for JPEG,
    // opj_compress for JPEG 2000. The JBIG2 segments were put together by hand around tiffcp's G4 data; the one
    // with shared data keeps its pattern dictionary there and draws nothing without it. MuPDF, Poppler and
    // Ghostscript draw the F from each.
    private const string CcittG4 = "82Bf/5aj///yC5H/lqP//+PgAgAg";
    private const string CcittG3 = "ABGwARsAEbABGwAbAvYANgXsAGwL2ADYF7ABtqAAbagAG2oABtqAAbagAG2oABtqAAbagAGwXIABsFyAAbBcgAGwXIABtqAAbagAG2oABtqAAbagAG2oABtqAAbagAEbABGwARsAEbA=";
    private const string Jbig2Plain = "AAAAADAAAQAAABMAAAAgAAAAIAAAAAAAAAAAAAAAAAAAASYAAQAAACcAAAAgAAAAIAAAAAAAAAAAAAHzYF//lqP///ILkf+Wo///4+ACACA=";
    private const string Jbig2Shared = "AAAAABAAAAAAAAwBBAQAAAABNv8AEAE=";
    private const string Jbig2UsesShared = "AAAAATAAAQAAABMAAAAgAAAAIAAAAAAAAAAAAAAAAAAAAhYgAAEAAAAwAAAAIAAAACAAAAAAAAAAAAABAAAACAAAAAgAAAAAAAAAAAQAAACRyyu8HgvGACAC";
    private const string JpegGrey = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAUDBAQEAwUEBAQFBQUGBwwIBwcHBw8LCwkMEQ8SEhEPERETFhwXExQaFRERGCEYGh0dHx8fExciJCIeJBweHx7/wAALCAAgACABAREA/8QAFgABAQEAAAAAAAAAAAAAAAAABwAI/8QALBAAAAIEDQUBAAAAAAAAAAAAABMREhQVAgcIFhcYISZBRWFjZwlHhaXkxP/aAAgBAQAAPwBllNR6ULTfus/Xy05gzEklbcNZJuiFcU2DNefi73/zirz8Xe/+cM0mWPSmmcF1nE5mbMGk443bgKoK1Stgi0Z6mnb7yX5RswQhjPqadvvJflFUY5R9B9AZpMsRdC04L0v18s2XsxJJu5DWSbohXFNjMBmU1EXTTN+9LiczTl7SccVuQFUFapWwRazCEP/Z";
    private const string JpegRgb = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAUDBAQEAwUEBAQFBQUGBwwIBwcHBw8LCwkMEQ8SEhEPERETFhwXExQaFRERGCEYGh0dHx8fExciJCIeJBweHx7/2wBDAQUFBQcGBw4ICA4eFBEUHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh4eHh7/wAARCAAgACADASIAAhEBAxEB/8QAFgABAQEAAAAAAAAAAAAAAAAABgAH/8QAKRAAAAIFDAMAAAAAAAAAAAAAABMCBxESFQgUFxglMURhYmal40aEw//EABgBAAMBAQAAAAAAAAAAAAAAAAAEBgEF/8QAIhEAAQQCAgEFAAAAAAAAAAAAAQACAwQREjFBgQVhcZGh/9oADAMBAAIRAxEAPwDclvLHo/hdjRKfnYkostzQk1r+VwAVjdm8n1Cle+L+38Rvom1ZtbQq0IJpoN3P2ydiODjpYFWN2byfUH6oVj0gRSxobMCcSaYY/oRYxzO8PhASFq5QkiLYa2jujuTjwfpYFK98X9v4iq5by4ztD9byuKQIXbMNmB2GNMMc1osY5neHwMJ9vrstWhBDVkw4bbDHvkcj548oCqFXFH8UtmJT8nDFFlv60mtfyuD4Qhq4Fq1LalM0xy48n86X/9k=";
    private const string Jpeg2000 = "AAAADGpQICANCocKAAAAFGZ0eXBqcDIgAAAAAGpwMiAAAAAtanAyaAAAABZpaGRyAAAAIAAAACAAAwcHAAAAAAAPY29scgEAAAAAABAAAANpanAyY/9P/1EALwAAAAAAIAAAACAAAAAAAAAAAAAAACAAAAAgAAAAAAAAAAAAAwcBAQcBAQcBAf9SAAwAAAABAQEEBAAB/1wAB0BASEhQ/2QAJQABQ3JlYXRlZCBieSBPcGVuSlBFRyB2ZXJzaW9uIDIuNS40/5AACgAAAAAC7gAB/5PPtqkT/39/bKf9TnN02731Mt5Y0ZUQoiMFQIZu+xhyBtJpdVTQ59Rww4FSAklr9tUYMop/7zbmN/5dsak4TUvOfII7lNiFl4dH1ftnKC4FUbb+re9RnSlEln29RuFXAqUrYGTDvu//ROOt9amqRfUagbdfb9CKtGxZYTBg3enXsBRoawUzfsnKO26MUZLK2nwGS5xAcg98YZFZmTv2GNOY3pRn6wYvdDvwhy4Fx9TsEU/3AaFnLFbN71KgQN++LWJLH0PB9Q+neOR9u5um3WgUIzHjsJEWRd3/f/+LQXSZ5cWJcxlMDYmjsfPGQGgoWE2nyoXGAYN0rpvcHHpkT0pl0/hj8JPDK0bFlbmeZfcxD4tGs1zg7r8XQxjB5xdNB5WmnEHMf9+D8B4zYq6+kajjtvW8HSIuqCnP9RiDaLf+F/vZnP9GV9Wy6GeRULeP/NntHQmBYRXUg0TmaJ4pNsvHAdaFjlgiRdxDCfoy0wyyRcQadeHFPH1jkpXq9ciqzBl3Ib02YfizTdv7AuyHay+aOA7LS9oOaPHxtoOzxthE8EN7f6B9B8faTR9pbB9QmBkcmhX2VqX+FIM2drmfP7i3BoWzjlkYAKovxXdv+gU2mqkKJudRG7sDTrx4en8oheGtbc+bGqP8eIJfVKLhNJeoIPMpayKSt+urQjobTFlRDG+oFfAhbuNIer43zY6edz4hky39OMHzoIPnTwHyEBhwmBX2VqX+FIM2dH8NmIYmnF2ZgNLn03AJKhgdXNG/Gw8BTrx4en8oheGtbc5OwS/siCsA5vLFhDpRcJpFrOkUUJNKfUpRFpwjbuNIer43zYzrC/kcQcfaSR9pZB9QkBhwmBX2VqX+FIM2drme5HLH6DNnHJW08NgQyUd6DY9bZoYOGxsPAU68eHp/KIXhrW3Pmxq7VwJ8BFKLhNHJnEMpnrExrKiJj4R82QriyVo/FpwjbuNIer43zY6ef/oXFCQl/9k=";

    /// <summary>Drawn on the form page, for a redaction to remove.</summary>
    public const string Secret = "Confidential";
    public const string FieldName = "Client";

    private const int Side = 32;
    private const string Grey8 = "/ColorSpace /DeviceGray /BitsPerComponent 8 ";
    private const string Rgb8 = "/ColorSpace /DeviceRGB /BitsPerComponent 8 ";
    private const string Bilevel = "/ColorSpace /DeviceGray /BitsPerComponent 1 ";

    private static readonly string[] Letter =
        ["........", ".######.", ".#......", ".#......", ".####...", ".#......", ".#......", "........"];

    private readonly List<(int Generation, byte[]? Body)> _objects = [];
    private readonly List<int> _pages = [];
    private readonly List<string> _names = [];
    private readonly int _catalog, _pageTree;

    /// <summary>What is on each page, in order.</summary>
    public IReadOnlyList<string> PageNames => _names;

    /// <summary>Pages, from 0, that hold one picture and nothing else.</summary>
    public IReadOnlyList<int> PicturePages { get; private set; } = [];

    /// <summary>The page, from 0, with the form field and <see cref="Secret"/>.</summary>
    public int FormPage { get; private set; }

    public byte[] Bytes { get; }

    /// <param name="version">1.4 is saved with plain objects, 1.5 and later with object streams.</param>
    public SaveLossFixture(string version)
    {
        _catalog = Reserve();
        _pageTree = Reserve();
        AddPictures();
        PicturePages = Enumerable.Range(0, _pages.Count).ToList();
        AddInlinePictures();
        AddGraphics();
        AddFonts();
        AddAnnotations();
        var form = AddFormPage();
        var layers = AddLayerPage();
        AddCatalog(form, layers);
        Set(_pageTree, $"<< /Type /Pages /Count {_pages.Count} /MediaBox [0 0 100 100] /Kids [{string.Join(' ', _pages.Select(p => $"{p} 0 R"))}] >>");
        Bytes = Write(version);
    }

    // ── Pictures ────────────────────────────────────────────────────────────

    private void AddPictures()
    {
        byte[] grey = Samples(1), rgb = Samples(3);
        Picture("no filter", Grey8, grey);
        Picture("Flate", Rgb8 + "/Filter /FlateDecode", Flate(rgb));
        Picture("Flate with a PNG predictor", Rgb8 + $"/Filter /FlateDecode /DecodeParms << /Predictor 15 /Colors 3 /Columns {Side} >>", Flate(PngUp(rgb, Side * 3)));
        Picture("Flate with a TIFF predictor", Rgb8 + $"/Filter /FlateDecode /DecodeParms << /Predictor 2 /Colors 3 /Columns {Side} >>", Flate(TiffDifferences(rgb, 3)));
        Picture("LZW", Grey8 + "/Filter /LZWDecode", Lzw(grey));
        Picture("LZW with a predictor", Grey8 + $"/Filter /LZWDecode /DecodeParms << /EarlyChange 0 /Predictor 2 /Colors 1 /Columns {Side} >>", Lzw(TiffDifferences(grey, 1)));
        Picture("run length", Grey8 + "/Filter /RunLengthDecode", RunLength(grey));
        Picture("ASCII hex over Flate", Grey8 + "/Filter [/ASCIIHexDecode /FlateDecode]", Ascii(Convert.ToHexString(Flate(grey)) + ">"));
        Picture("ASCII 85 over LZW with a predictor",
            Grey8 + $"/Filter [/ASCII85Decode /LZWDecode] /DecodeParms [null << /Predictor 2 /Colors 1 /Columns {Side} >>]", Ascii85(Lzw(TiffDifferences(grey, 1))));
        Picture("Flate named in an object of its own", Grey8 + $"/Filter {Object("[/FlateDecode]")} 0 R", Flate(grey));
        Picture("Flate and its predictor named in objects of their own",
            Rgb8 + $"/Filter [{Object("/FlateDecode")} 0 R] /DecodeParms [{Object($"<< /Predictor 15 /Colors 3 /Columns {Side} >>")} 0 R]", Flate(PngUp(rgb, Side * 3)));
        Picture("JPEG, grey", Grey8 + "/Filter /DCTDecode", Convert.FromBase64String(JpegGrey));
        Picture("JPEG, colour, with its own settings", Rgb8 + "/Filter /DCTDecode /DecodeParms << /ColorTransform 1 >> /Interpolate true /Intent /Perceptual", Convert.FromBase64String(JpegRgb));
        Picture("JPEG inside Flate", Rgb8 + "/Filter [/FlateDecode /DCTDecode] /DecodeParms [null null]", Flate(Convert.FromBase64String(JpegRgb)));
        Picture("JPEG 2000", "/Filter /JPXDecode", Convert.FromBase64String(Jpeg2000));
        Picture("CCITT group 4", Bilevel + $"/Filter /CCITTFaxDecode /DecodeParms << /K -1 /Columns {Side} /Rows {Side} >>", Convert.FromBase64String(CcittG4));
        Picture("CCITT group 3", Bilevel + $"/Filter [/CCITTFaxDecode] /DecodeParms [<< /K 0 /Columns {Side} /Rows {Side} /EndOfLine true >>]", Convert.FromBase64String(CcittG3));
        Picture("JBIG2", Bilevel + "/Filter /JBIG2Decode", Convert.FromBase64String(Jbig2Plain));

        var shared = Stream("", Convert.FromBase64String(Jbig2Shared));
        var usesShared = Convert.FromBase64String(Jbig2UsesShared);
        Picture("JBIG2 with shared data", Bilevel + $"/Filter /JBIG2Decode /DecodeParms << /JBIG2Globals {shared} 0 R >>", usesShared);
        Picture("JBIG2 with the same shared data", Bilevel + $"/Filter [/JBIG2Decode] /DecodeParms [<< /JBIG2Globals {shared} 0 R >>]", usesShared);
        Picture("JBIG2 inside Flate, its shared data also packed",
            Bilevel + $"/Filter [/FlateDecode /JBIG2Decode] /DecodeParms [null << /JBIG2Globals {Stream("/Filter /FlateDecode", Flate(Convert.FromBase64String(Jbig2Shared)))} 0 R >>]", Flate(usesShared));
        var parameters = Object($"<< /JBIG2Globals {Stream("", Convert.FromBase64String(Jbig2Shared))} 0 R >>");
        Picture("JBIG2 with its settings in an object of their own", Bilevel + $"/Filter /JBIG2Decode /DecodeParms {parameters} 0 R", usesShared);

        // Masks. The mask shows the F of a plain dark picture.
        var dark = new byte[Side * Side];
        var inverted = grey.Select(v => (byte)(255 - v)).ToArray();
        var softMask = Image(Grey8 + "/Matte [0] /Filter /FlateDecode", Flate(inverted));
        var stencil = Image("/ImageMask true /BitsPerComponent 1 /Filter /FlateDecode", Flate(Bits(dark: false)));
        Picture("a soft mask", Grey8 + $"/SMask {softMask} 0 R", dark);
        Picture("a stencil mask", Grey8 + $"/Mask {stencil} 0 R", dark);
        Picture("a colour-key mask", Grey8 + "/Mask [255 255]", grey);
        Picture("a picture that is a stencil", "/ImageMask true /BitsPerComponent 1 /Decode [0 1] /Filter /FlateDecode", Flate(Bits(dark: false)));

        // Colour that is kept in a stream or an array.
        var profile = Stream("/N 3 /Alternate /DeviceRGB /Filter /FlateDecode", Flate(JpxColourFixtures.LinearSrgbPrimariesProfile()));
        Picture("a colour profile", $"/ColorSpace [/ICCBased {profile} 0 R] /BitsPerComponent 8 /Filter /FlateDecode", Flate(rgb));
        var palette = Stream("", [250, 240, 200, 200, 30, 40]);
        Picture("a palette in a stream", $"/ColorSpace [/Indexed [/ICCBased {profile} 0 R] 1 {palette} 0 R] /BitsPerComponent 8", grey.Select(v => (byte)(v == 0 ? 1 : 0)).ToArray());
        Picture("a palette in a string", "/ColorSpace [/Indexed /DeviceRGB 1 (\\372\\360\\310\\000\\r\\n)] /BitsPerComponent 1 /Decode [1 0]", Bits(dark: false));
        var tint = Stream("/FunctionType 4 /Domain [0 1] /Range [0 1 0 1 0 1 0 1]", Ascii("{ dup 0.5 mul exch dup 0.8 mul exch 0 exch }"));
        Picture("a spot colour", $"/ColorSpace [/Separation /Spot#20Blue /DeviceCMYK {tint} 0 R] /BitsPerComponent 8", inverted);
        var sampled = Stream("/FunctionType 0 /Domain [0 1 0 1] /Range [0 1 0 1 0 1 0 1] /Size [2 2] /BitsPerSample 8", [0, 0, 0, 0, 255, 0, 0, 0, 0, 255, 0, 0, 255, 255, 0, 255]);
        Picture("two inks",
            $"/ColorSpace [/DeviceN [/Cyan /Varnish] /DeviceCMYK {sampled} 0 R << /Subtype /DeviceN /Colorants << /Varnish [/Separation /Varnish /DeviceCMYK {tint} 0 R] >> >>] /BitsPerComponent 8",
            inverted.SelectMany(v => new[] { v, v }).ToArray());
        Picture("calibrated and Lab colour", "/ColorSpace [/Lab << /WhitePoint [0.9505 1 1.089] /Range [-100 100 -100 100] >>] /BitsPerComponent 8",
            grey.SelectMany(v => new byte[] { v, 128, 128 }).ToArray());

        // What else may hang from a picture.
        var alternate = Image(Grey8, grey);
        var metadata = Stream("/Type /Metadata /Subtype /XML", Ascii("<x:xmpmeta xmlns:x='adobe:ns:meta/'>picture</x:xmpmeta>"));
        Picture("another version of the picture, and metadata",
            Grey8 + $"/Alternates [<< /Image {alternate} 0 R /DefaultForPrinting true >>] /Metadata {metadata} 0 R /Name /I", grey);
    }

    private void Picture(string name, string entries, byte[] data) =>
        Page(name, $"/XObject << /I {Image(entries, data)} 0 R >>", "0.1 g 0.1 G q 80 0 0 80 10 10 cm /I Do Q");

    private int Image(string entries, byte[] data) =>
        Stream($"/Type /XObject /Subtype /Image /Width {Side} /Height {Side} {entries}", data);

    private void AddInlinePictures()
    {
        var content = new MemoryStream();
        void Inline(int x, int y, string entries, byte[] data)
        {
            content.Write(Ascii($"q 40 0 0 40 {x} {y} cm BI /W {Side} /H {Side} {entries} ID "));
            content.Write(data);
            content.Write(Ascii("\nEI Q\n"));
        }
        var grey = Samples(1);
        Inline(5, 5, "/CS /G /BPC 8", grey);
        Inline(55, 5, "/CS /G /BPC 8 /F [/A85 /Fl]", Ascii85(Flate(grey)));
        Inline(5, 55, $"/CS /G /BPC 1 /F /CCF /DP << /K -1 /Columns {Side} /Rows {Side} >>", Convert.FromBase64String(CcittG4));
        Inline(55, 55, "/CS /Named /BPC 8 /F /RL", RunLength(grey.Select(v => (byte)(v == 0 ? 1 : 0)).ToArray()));
        Page("pictures inside the page content", $"/ColorSpace << /Named [/Indexed /DeviceRGB 1 {Stream("", [250, 240, 200, 200, 30, 40])} 0 R] >>", content.ToArray());
    }

    // ── Drawing ─────────────────────────────────────────────────────────────

    private void AddGraphics()
    {
        var picture = Image(Grey8 + "/Filter /FlateDecode", Flate(Samples(1)));
        var inner = Stream($"/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /XObject << /P {picture} 0 R >> >>", Ascii("q 40 0 0 40 5 5 cm /P Do Q"));
        var group = Stream($"/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Matrix [1 0 0 1 0 0] /Group << /S /Transparency /CS /DeviceGray /I true >> /Resources << /XObject << /In {inner} 0 R >> >>",
            Ascii("1 g 0 0 100 100 re f /In Do"));
        var transfer = Stream("/FunctionType 4 /Domain [0 1] /Range [0 1]", Ascii("{ 1 exch sub }"));
        var halftone = Stream("/Type /Halftone /HalftoneType 6 /Width 2 /Height 2", [10, 80, 160, 240]);
        Page("a form inside a form, a soft-mask group and a halftone",
            $"/ExtGState << /G << /SMask << /Type /Mask /S /Luminosity /G {group} 0 R /BC [0] /TR {transfer} 0 R >> /HT {halftone} 0 R /TR2 /Default /ca 0.75 >> >> /XObject << /In {inner} 0 R >>",
            "/In Do /G gs 0 0 1 rg 0 0 100 100 re f");

        var tile = Stream("/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 "
            + $"/Resources << /XObject << /P {picture} 0 R >> >> /Matrix [1 0 0 1 2.5 0.000125]", Ascii("q 9 0 0 9 0 0 cm /P Do Q"));
        var ramp = Stream("/FunctionType 0 /Domain [0 1] /Range [0 1 0 1 0 1] /Size [2] /BitsPerSample 8 /Filter /FlateDecode", Flate([255, 0, 0, 0, 0, 255]));
        var mesh = Stream("/ShadingType 4 /ColorSpace /DeviceRGB /BitsPerCoordinate 8 /BitsPerComponent 8 /BitsPerFlag 8 /Decode [0 100 0 100 0 1 0 1 0 1]",
            [0, 130, 10, 255, 0, 0, 0, 250, 10, 0, 255, 0, 0, 190, 120, 0, 0, 255]);
        Page("a tiling pattern, a shading and a mesh",
            $"/Pattern << /T {tile} 0 R /S << /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 50 0] /Function {ramp} 0 R /Extend [true true] >> >> >> /Shading << /M {mesh} 0 R >>",
            "/Pattern cs /T scn 0 50 50 50 re f /S scn 50 50 50 50 re f /M sh");
    }

    // ── Fonts ───────────────────────────────────────────────────────────────

    private void AddFonts()
    {
        var compact = Stream("/Subtype /Type1C /Filter /FlateDecode", Flate(Resource("Inconsolata.cff")));
        var trueType = File.ReadAllBytes(TestRepoLayout.FindFile("Excise.Core.Tests", "Fixtures", "Fonts", "DejaVuSans.ttf")
            ?? throw new FileNotFoundException(TestRepoLayout.AbsenceReason("DejaVuSans.ttf", "Excise.Core.Tests/Fixtures/Fonts/DejaVuSans.ttf")));
        var trueTypeProgram = Stream($"/Length1 {trueType.Length} /Filter /FlateDecode", Flate(trueType));
        var toUnicode = Stream("", Ascii("""
            /CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /X def /CMapType 2 def
            1 begincodespacerange <00> <FF> endcodespacerange 1 beginbfchar <41> <0041> endbfchar
            endcmap end end
            """));
        var descriptor = "/Type /FontDescriptor /Flags 32 /FontBBox [-100 -300 1200 1000] /ItalicAngle 0 /Ascent 900 /Descent -200 /CapHeight 700 /StemV 80";
        var compactFont = Object($"<< /Type /Font /Subtype /Type1 /BaseFont /ABCDEF+Inconsolata /FirstChar 65 /LastChar 65 /Widths [500] /ToUnicode {toUnicode} 0 R "
            + $"/FontDescriptor {Object($"<< {descriptor} /FontName /ABCDEF+Inconsolata /FontFile3 {compact} 0 R /CharSet (/A) >>")} 0 R /Encoding << /Differences [65 /A] >> >>");
        var trueTypeFont = Object("<< /Type /Font /Subtype /TrueType /BaseFont /ABCDEF+DejaVuSans /FirstChar 65 /LastChar 65 /Widths [684] /Encoding /WinAnsiEncoding "
            + $"/FontDescriptor {Object($"<< {descriptor} /FontName /ABCDEF+DejaVuSans /FontFile2 {trueTypeProgram} 0 R >>")} 0 R >>");
        var parentMap = Stream("/Type /CMap /CMapName /Parent /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >>", CMap("Parent", ""));
        var map = Stream($"/Type /CMap /CMapName /Child /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /UseCMap {parentMap} 0 R", CMap("Child", "/Parent usecmap"));
        var glyphs = new byte[256];
        glyphs[0x41 * 2 + 1] = 36;
        var composite = Object($"<< /Type /Font /Subtype /Type0 /BaseFont /ABCDEF+DejaVuSans /Encoding {map} 0 R /ToUnicode {toUnicode} 0 R /DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 "
            + "/BaseFont /ABCDEF+DejaVuSans /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 684 /W [65 [684]] "
            + $"/CIDToGIDMap {Stream("", glyphs)} 0 R /FontDescriptor << {descriptor} /FontName /ABCDEF+DejaVuSans /FontFile2 {trueTypeProgram} 0 R /CIDSet {Stream("", [0xFF, 0x80])} 0 R >> >>] >>");
        var drawn = Object($"<< /Type /Font /Subtype /Type3 /FontBBox [0 0 2048 2048] /FontMatrix [0.00048828125 0 0 0.00048828125 0 0] /FirstChar 65 /LastChar 65 /Widths [2048] "
            + $"/CharProcs << /A {Stream("", Ascii("2048 0 0 0 2048 2048 d1 200 200 1600 1600 re f"))} 0 R >> /Encoding << /Differences [65 /A] >> /Resources << >> >>");
        // A Type 1 program: kept, not drawn.
        var type1 = Object($"<< /Type /Font /Subtype /Type1 /BaseFont /ABCDEF+Old /FirstChar 65 /LastChar 65 /Widths [500] /FontDescriptor << {descriptor} /FontName /ABCDEF+Old "
            + $"/FontFile {Stream("/Length1 10 /Length2 10 /Length3 10", Enumerable.Range(0, 30).Select(i => (byte)(i * 8)).ToArray())} 0 R >> >>");
        Page("fonts", $"/Font << /C {compactFont} 0 R /T {trueTypeFont} 0 R /Z {composite} 0 R /D {drawn} 0 R /O {type1} 0 R >>",
            "BT /C 30 Tf 5 60 Td (A) Tj /T 30 Tf 40 0 Td (A) Tj /Z 30 Tf -40 -50 Td <0041> Tj /D 30 Tf 40 0 Td (A) Tj ET");

        static byte[] CMap(string name, string use) => Ascii($"""
            /CIDInit /ProcSet findresource begin 12 dict begin begincmap {use} /CMapName /{name} def /CMapType 1 def
            1 begincodespacerange <0000> <FFFF> endcodespacerange 1 begincidrange <0000> <00FF> 0 endcidrange
            endcmap end end
            """);
    }

    // ── Annotations and media ───────────────────────────────────────────────

    private void AddAnnotations()
    {
        var picture = Image(Rgb8 + "/Filter /DCTDecode", Convert.FromBase64String(JpegRgb));
        string Look(string content) => $"{Stream($"/Type /XObject /Subtype /Form /BBox [0 0 30 30] /Resources << /XObject << /P {picture} 0 R >> >>", Ascii(content))} 0 R";
        var attached = Object($"<< /Type /Filespec /F (note.txt) /UF (note.txt) /EF << /F {Stream("/Type /EmbeddedFile /Subtype /text#2Fplain /Params << /Size 9 /ModDate (D:20261224120000Z) >>", Ascii("on a page"))} 0 R >> >>");
        var sound = Stream("/Type /Sound /R 8000 /B 8 /C 1 /E /Signed", Enumerable.Range(0, 64).Select(i => (byte)(i * 4)).ToArray());
        var clip = Object($"<< /Type /Filespec /F (clip.mp4) /EF << /F {Stream("/Type /EmbeddedFile", Ascii("not really a film"))} 0 R >> >>");
        var model = Stream($"/Type /3D /Subtype /U3D /OnInstantiate {Stream("", Ascii("// nothing"))} 0 R", Ascii("not really a model"));
        var note = Reserve();
        var popup = Object($"<< /Type /Annot /Subtype /Popup /Rect [60 60 90 90] /Parent {note} 0 R >>");
        Set(note, $"<< /Type /Annot /Subtype /Text /Rect [5 60 25 80] /Contents (A note) /RC (<body>A note</body>) /Popup {popup} 0 R /AP << /N {Look("q 20 0 0 20 0 0 cm /P Do Q")} >> /F 4 >>");
        string[] annotations =
        [
            $"{note} 0 R", $"{popup} 0 R",
            $"<< /Type /Annot /Subtype /Stamp /Rect [30 60 55 85] /F 4 /AP << /N {Look("q 30 0 0 30 0 0 cm /P Do Q")} /D << /On {Look("0 0 30 30 re f")} /Off {Look("")} >> >> /AS /On >>",
            $"<< /Type /Annot /Subtype /FileAttachment /Rect [5 30 25 50] /F 4 /FS {attached} 0 R /AP << /N {Look("0 0 30 30 re S")} >> >>",
            $"<< /Type /Annot /Subtype /Sound /Rect [30 30 40 40] /F 6 /Sound {sound} 0 R >>",
            $"<< /Type /Annot /Subtype /Screen /Rect [45 30 55 40] /F 6 /A << /S /Rendition /OP 0 /R << /S /MR /C << /S /MCD /CT (video/mp4) /D {clip} 0 R >> >> >> >>",
            $"<< /Type /Annot /Subtype /3D /Rect [5 5 25 25] /F 6 /3DD {model} 0 R >>",
            $"<< /Type /Annot /Subtype /RichMedia /Rect [30 5 50 25] /F 6 /RichMediaContent << /Assets << /Names [(clip.mp4) {clip} 0 R] >> >> >>",
            $"<< /Type /Annot /Subtype /Link /Rect [60 5 90 25] /Dest [{_pages[0]} 0 R /XYZ 0 100 null] /Border [0 0 0] >>",
        ];
        Page("annotations and media", "", "0.9 g 0 0 100 100 re f", $"/Annots [{string.Join(' ', annotations)}]");
    }

    // ── Form, layers and the document ───────────────────────────────────────

    private string AddFormPage()
    {
        var font = Object("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        string Look(string content) => $"{Stream($"/Type /XObject /Subtype /Form /BBox [0 0 60 14] /Resources << /Font << /F {font} 0 R >> >>", Ascii(content))} 0 R";
        var field = Object($"<< /Type /Annot /Subtype /Widget /FT /Tx /T ({FieldName}) /TU (The client) /V (Ann) /DA (/F 10 Tf 0 g) /F 4 /Rect [10 70 70 84] /AP << /N {Look("/Tx BMC BT /F 10 Tf 2 3 Td (Ann) Tj ET EMC")} >> >>");
        var box = Object($"<< /Type /Annot /Subtype /Widget /FT /Btn /T (Agreed) /V /Yes#20Sir /AS /Yes#20Sir /F 4 /Rect [75 70 89 84] /AP << /N << /Yes#20Sir {Look("2 2 10 10 re f")} /Off {Look("2 2 10 10 re S")} >> >> >>");
        var picture = Image(Bilevel + "/Filter /JBIG2Decode", Convert.FromBase64String(Jbig2Plain));
        FormPage = _pages.Count;
        Page("a form", $"/Font << /F {font} 0 R >> /XObject << /P {picture} 0 R >>",
            $"BT /F 10 Tf 10 50 Td ({Secret}) Tj 0 -15 Td (Public) Tj ET q 20 0 0 20 70 5 cm /P Do Q", $"/Annots [{field} 0 R {box} 0 R]");
        return $"/AcroForm << /Fields [{field} 0 R {box} 0 R] /DA (/F 10 Tf 0 g) /DR << /Font << /F {font} 0 R >> >> >>";
    }

    private string AddLayerPage()
    {
        int shown = Object("<< /Type /OCG /Name (Shown) >>"), hidden = Object("<< /Type /OCG /Name (Hidden) >>");
        Page("a hidden layer", $"/Properties << /A {shown} 0 R /B {hidden} 0 R >>",
            "/OC /A BDC 0 0 1 rg 10 10 30 80 re f EMC /OC /B BDC 1 0 0 rg 60 10 30 80 re f EMC");
        return $"/OCProperties << /OCGs [{shown} 0 R {hidden} 0 R] /D << /Name (Usual) /Order [{shown} 0 R {hidden} 0 R] /OFF [{hidden} 0 R] >> >>";
    }

    private void AddCatalog(string form, string layers)
    {
        string File(string name, byte[] data, string entries = "") =>
            $"{Object($"<< /Type /Filespec /F ({name}) /UF ({name}) /Desc (Attached) /AFRelationship /Data /EF << /F {Stream($"/Type /EmbeddedFile {entries}", data)} 0 R >> >>")} 0 R";
        var table = File("table.csv", Flate(Ascii("a,b\n1,2\n")), "/Subtype /text#2Fcsv /Filter /FlateDecode");
        var empty = File("empty.txt", []);
        var script = Object($"<< /S /JavaScript /JS {Stream("", Ascii("var kept = true;"))} 0 R >>");
        var metadata = Stream("/Type /Metadata /Subtype /XML", Ascii("<x:xmpmeta xmlns:x='adobe:ns:meta/'>document</x:xmpmeta>"));
        var privateData = Stream("", Ascii("private"));
        var element = Reserve();
        var tree = Object($"<< /Type /StructTreeRoot /K [{element} 0 R] /ParentTree << /Nums [0 [{element} 0 R]] >> /RoleMap << /Titre /H1 >> >>");
        Set(element, $"<< /Type /StructElem /S /Titre /P {tree} 0 R /Pg {_pages[0]} 0 R /Alt (The letter F) /K 0 >>");
        int bookmarks = Reserve(), bookmark = Reserve();
        Set(bookmarks, $"<< /Type /Outlines /First {bookmark} 0 R /Last {bookmark} 0 R /Count 1 >>");
        Set(bookmark, $"<< /Title (First) /Parent {bookmarks} 0 R /Dest (start) /C [1 0 0] /F 2 >>");

        // Things a writer could spell wrongly. The key #C9 is one byte that is not text; the last object has generation 3.
        var numbers = "[0 -0 1 -1 2147483647 0.5 -.25 4. 123456.789 0.00001 0.0000005 98765432.125]";
        var strings = "[() (a\\(b\\)c\\\\) (line\\nbreak\\r\\n\\t) <00FF80> <FEFF00E9> (\\376\\377\\000A) (\\000\\001\\377)]";
        var generation = Reserve(generation: 3);
        Set(generation, "<< /Kept true >>");
        var length = Object("5");
        var measured = Add(Join(Ascii($"<< /Length {length} 0 R >>\nstream\n"), Ascii("12345"), Ascii("\nendstream")));
        Set(_catalog, $"""
            << /Type /Catalog /Pages {_pageTree} 0 R {form} {layers}
            /Names << /EmbeddedFiles << /Names [(empty) {empty} (table) {table}] >> /JavaScript << /Names [(start) {script} 0 R] >> /Dests << /Names [(start) [{_pages[0]} 0 R /Fit]] >> >>
            /AF [{table}] /Metadata {metadata} 0 R /Outlines {bookmarks} 0 R /StructTreeRoot {tree} 0 R /MarkInfo << /Marked true >> /Lang (en-US)
            /OutputIntents [<< /Type /OutputIntent /S /GTS_PDFX /OutputConditionIdentifier (Custom) >>]
            /PageLabels << /Nums [0 << /S /r >> 2 << /S /D /P (A-) >>] >> /ViewerPreferences << /DisplayDocTitle true >>
            /DSS << /Certs [{Stream("", [1, 2, 3])} 0 R] /CRLs [{Stream("", [4, 5, 6])} 0 R] >>
            /PieceInfo << /Other << /LastModified (D:20261224120000Z) /Private {privateData} 0 R >> >>
            /Kept << /#C9t#E9 true /A#20B#23C null /Numbers {numbers} /Strings {strings} /Empty [] /EmptyDictionary << >> /Generation {generation} 3 R
            /Unknown {Stream("/Filter /NoSuchFilter", [9, 8, 7])} 0 R /Nothing {Stream("", [])} 0 R /Measured {measured} 0 R
            /External {Stream("/F (elsewhere.bin) /FFilter /FlateDecode", [])} 0 R /Undefined 9999 0 R >> >>
            """);
    }

    private void Page(string name, string resources, string content, string entries = "") => Page(name, resources, Ascii(content), entries);

    private void Page(string name, string resources, byte[] content, string entries = "")
    {
        var middle = content.Length / 2;
        while (middle > 0 && middle < content.Length && name == "fonts" && content[middle] != ' ') middle++;
        // The font page keeps its content in two streams.
        var contents = name == "fonts"
            ? $"[{Stream("", content[..middle])} 0 R {Stream("/Filter /FlateDecode", Flate(content[middle..]))} 0 R]"
            : $"{Stream("", content)} 0 R";
        var thumbnail = _pages.Count == 0
            // The printer's colours are on the page, where MuPDF does not use them: pages put into another file
            // take that file's own, and must still draw the same.
            ? $"/OutputIntents [<< /Type /OutputIntent /S /GTS_PDFX /OutputConditionIdentifier (Page) /DestOutputProfile {Stream("/N 3", JpxColourFixtures.LinearSrgbPrimariesProfile())} 0 R >>] /Thumb {Stream($"/Width {Side} /Height {Side} {Grey8}", Samples(1))} 0 R /StructParents 0 /Metadata {Stream("/Type /Metadata /Subtype /XML", Ascii("<page/>"))} 0 R"
            : "";
        _names.Add(name);
        _pages.Add(Object($"<< /Type /Page /Parent {_pageTree} 0 R /Resources << {resources} >> /Contents {contents} {thumbnail} {entries} >>"));
    }

    // ── Objects ─────────────────────────────────────────────────────────────

    private int Reserve(int generation = 0)
    {
        _objects.Add((generation, null));
        return _objects.Count;
    }

    private void Set(int number, string body) => _objects[number - 1] = (_objects[number - 1].Generation, Ascii(body));

    private int Add(byte[] body)
    {
        _objects.Add((0, body));
        return _objects.Count;
    }

    private int Object(string body) => Add(Ascii(body));

    private int Stream(string entries, byte[] data) =>
        Add(Join(Ascii($"<< {entries} /Length {data.Length} >>\nstream\n"), data, Ascii("\nendstream")));

    private byte[] Write(string version)
    {
        using var output = new MemoryStream();
        output.Write(Ascii($"%PDF-{version}\n%\u00e2\u00e3\u00cf\u00d3\n"));
        var info = Object("<< /Title (Every kind of stream) /Producer (Excise tests) /CreationDate (D:20261224120000Z) >>");
        var offsets = new List<long>();
        for (var i = 0; i < _objects.Count; i++)
        {
            offsets.Add(output.Position);
            output.Write(Ascii($"{i + 1} {_objects[i].Generation} obj\n"));
            output.Write(_objects[i].Body!);
            output.Write(Ascii("\nendobj\n"));
        }
        var table = output.Position;
        output.Write(Ascii($"xref\n0 {_objects.Count + 1}\n0000000000 65535 f \n"));
        for (var i = 0; i < offsets.Count; i++)
            output.Write(Ascii(string.Create(CultureInfo.InvariantCulture, $"{offsets[i]:D10} {_objects[i].Generation:D5} n \n")));
        output.Write(Ascii($"trailer\n<< /Size {_objects.Count + 1} /Root {_catalog} 0 R /Info {info} 0 R /ID [<0102030405060708090A0B0C0D0E0F10> <0102030405060708090A0B0C0D0E0F10>] >>\nstartxref\n{table}\n%%EOF\n"));
        return output.ToArray();
    }

    // ── Bytes ───────────────────────────────────────────────────────────────

    private static bool IsDark(int x, int y) => Letter[y / 4][x / 4] == '#';

    /// <summary>The F as 8-bit samples: 0 on 255, or dark red on cream.</summary>
    private static byte[] Samples(int components)
    {
        var samples = new List<byte>();
        for (var y = 0; y < Side; y++)
        {
            for (var x = 0; x < Side; x++)
            {
                samples.AddRange(components == 1
                    ? [(byte)(IsDark(x, y) ? 0 : 255)]
                    : IsDark(x, y) ? new byte[] { 120, 10, 20 } : [250, 240, 200]);
            }
        }
        return samples.ToArray();
    }

    /// <summary>The F as one bit a pixel, set where it is dark or where it is not.</summary>
    private static byte[] Bits(bool dark)
    {
        var bits = new byte[Side * Side / 8];
        for (var i = 0; i < Side * Side; i++)
        {
            if (IsDark(i % Side, i / Side) == dark)
                bits[i / 8] |= (byte)(0x80 >> (i % 8));
        }
        return bits;
    }

    private static byte[] Flate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest))
            zlib.Write(data);
        return output.ToArray();
    }

    /// <summary>Each row as its difference from the row above (§7.4.4.4), behind PNG's "up" byte.</summary>
    private static byte[] PngUp(byte[] data, int rowBytes)
    {
        var output = new List<byte>();
        for (var i = 0; i < data.Length; i++)
        {
            if (i % rowBytes == 0) output.Add(2);
            output.Add((byte)(data[i] - (i < rowBytes ? 0 : data[i - rowBytes])));
        }
        return output.ToArray();
    }

    private static byte[] TiffDifferences(byte[] data, int components) =>
        data.Select((value, i) => i % (Side * components) < components ? value : (byte)(value - data[i - components])).ToArray();

    /// <summary>LZW that never uses its table: every code is nine bits, with a clear before they would grow (§7.4.4.2).</summary>
    private static byte[] Lzw(byte[] data)
    {
        var output = new List<byte>();
        int pending = 0, bits = 0;
        void Code(int code)
        {
            pending = (pending << 9) | code;
            for (bits += 9; bits >= 8; bits -= 8)
                output.Add((byte)(pending >> (bits - 8)));
            pending &= (1 << bits) - 1;
        }
        for (var i = 0; i < data.Length; i++)
        {
            if (i % 200 == 0) Code(256);
            Code(data[i]);
        }
        Code(257);
        if (bits > 0) output.Add((byte)(pending << (8 - bits)));
        return output.ToArray();
    }

    private static byte[] RunLength(byte[] data)
    {
        var output = new List<byte>();
        for (var i = 0; i < data.Length;)
        {
            var run = 1;
            while (run < 128 && i + run < data.Length && data[i + run] == data[i]) run++;
            output.Add(run == 1 ? (byte)0 : (byte)(257 - run));
            output.Add(data[i]);
            i += run;
        }
        output.Add(128);
        return output.ToArray();
    }

    private static byte[] Ascii85(byte[] data)
    {
        var text = new StringBuilder();
        for (var i = 0; i < data.Length; i += 4)
        {
            var count = Math.Min(4, data.Length - i);
            uint value = 0;
            for (var j = 0; j < 4; j++)
                value = (value << 8) | (j < count ? data[i + j] : (byte)0);
            if (value == 0 && count == 4) { text.Append('z'); continue; }
            var digits = new char[5];
            for (var j = 4; j >= 0; j--, value /= 85)
                digits[j] = (char)('!' + value % 85);
            text.Append(digits, 0, count + 1);
        }
        return Ascii(text.Append("~>").ToString());
    }

    private static byte[] Resource(string name)
    {
        using var stream = typeof(SaveLossFixture).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"no embedded resource {name}");
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] Join(params byte[][] parts) => parts.SelectMany(part => part).ToArray();

    private static byte[] Ascii(string text) => Encoding.Latin1.GetBytes(text);
}
