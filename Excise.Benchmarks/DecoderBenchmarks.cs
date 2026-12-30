using BenchmarkDotNet.Attributes;
using BitMiracle.LibJpeg.Classic;
using Excise.Objects.Filters;
using Excise.Objects.Primitives;

namespace Excise.Benchmarks;

/// <summary>
/// The image decoders that are Excise's own, one Letter page at 300 dpi each, without parsing or drawing:
/// <c>bench/run-benchmarks.sh benchmarkdotnet --filter '*Decoder*'</c>. Pages/ holds one page of text,
/// written by jbig2enc and libtiff; the JPEG, a CMYK one because Skia decodes the ordinary kinds, is made here.
/// </summary>
[MemoryDiagnoser]
public class DecoderBenchmarks
{
    private const int Width = 2550, Height = 3300;

    private byte[] _jbig2 = [], _jbig2Symbols = [], _jbig2Globals = [], _fax = [], _jpeg = [];

    [GlobalSetup]
    public void Setup()
    {
        _jbig2 = Page("letter-300dpi.jb2");
        _jbig2Symbols = Page("letter-300dpi-symbols.jb2");
        _jbig2Globals = Page("letter-300dpi-symbols.globals.jb2");
        _fax = Page("letter-300dpi.g4");
        _jpeg = CmykJpeg();
        // A decoder that gives up early would look fast.
        foreach (var length in new[] { Jbig2Generic(), Jbig2Symbols(), FaxGroup4() })
            if (length != (Width + 7) / 8 * Height)
                throw new InvalidOperationException($"A page decoded to {length} bytes.");
    }

    [Benchmark]
    public int Jbig2Generic() => Decode("JBIG2Decode", _jbig2, null);

    [Benchmark]
    public int Jbig2Symbols()
    {
        var parameters = new PdfDictionary();
        parameters.Set("JBIG2Globals", new PdfStream(new PdfDictionary(), _jbig2Globals));
        return Decode("JBIG2Decode", _jbig2Symbols, parameters);
    }

    [Benchmark]
    public int FaxGroup4()
    {
        var parameters = new PdfDictionary();
        parameters.SetInt("K", -1);
        parameters.SetInt("Columns", Width);
        parameters.SetInt("Rows", Height);
        return Decode("CCITTFaxDecode", _fax, parameters);
    }

    [Benchmark]
    public int JpegCmyk()
    {
        var decompressor = new jpeg_decompress_struct();
        decompressor.jpeg_stdio_src(new MemoryStream(_jpeg));
        decompressor.jpeg_read_header(true);
        decompressor.jpeg_start_decompress();
        var row = new[] { new byte[Width * 4] };
        while (decompressor.Output_scanline < decompressor.Output_height)
            decompressor.jpeg_read_scanlines(row, 1);
        return decompressor.Output_scanline;
    }

    private static int Decode(string filter, byte[] data, PdfDictionary? parameters)
    {
        var dictionary = new PdfDictionary();
        dictionary.SetName("Filter", filter);
        dictionary.SetInt("Width", Width);
        dictionary.SetInt("Height", Height);
        if (parameters != null)
            dictionary.Set("DecodeParms", parameters);
        var stream = new PdfStream(dictionary, data);
        new StreamDecompressor().Decompress(stream);
        return stream.DecodedData.Length;
    }

    private static byte[] Page(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Pages", name));

    private static byte[] CmykJpeg()
    {
        using var output = new MemoryStream();
        var compressor = new jpeg_compress_struct();
        compressor.jpeg_stdio_dest(output);
        compressor.Image_width = Width;
        compressor.Image_height = Height;
        compressor.Input_components = 4;
        compressor.In_color_space = J_COLOR_SPACE.JCS_CMYK;
        compressor.jpeg_set_defaults();
        compressor.jpeg_start_compress(true);
        var row = new[] { new byte[Width * 4] };
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < row[0].Length; x++)
                row[0][x] = (byte)((x / 9) ^ (y / 7) ^ (x * y / 5000));
            compressor.jpeg_write_scanlines(row, 1);
        }

        compressor.jpeg_finish_compress();
        return output.ToArray();
    }
}
