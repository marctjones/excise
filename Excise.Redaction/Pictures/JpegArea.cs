using BitMiracle.LibJpeg.Classic;
using Excise.Objects;
using Excise.Objects.Filters;
using Excise.Objects.Pictures;

namespace Excise.Redaction.Pictures;

/// <summary>Pixels of a picture: from <paramref name="Left"/> and <paramref name="Top"/> up to, not with, the others.</summary>
internal readonly record struct PixelBox(int Left, int Top, int Right, int Bottom);

/// <summary>
/// Blanks a part of a JPEG without coding the rest again: a JPEG is made of blocks of 8 by 8 samples, and those outside
/// the areas keep their numbers. So the picture loses no quality, and the file doesn't grow.
/// </summary>
/// <remarks>
/// A block wholly inside is replaced by one color. One at the edge is turned into samples, loses the covered ones, and
/// is coded again from the others. What the first compression smeared from the covered samples into others of the same
/// block stays, as faint noise that is on the page to see before and after.
/// </remarks>
internal static class JpegArea
{
    private const int Side = 8, Samples = Side * Side, MaxScans = 100;

    private static readonly double[] Cosines = Enumerable.Range(0, Samples)
        .Select(i => (Frequency: i / Side, At: i % Side))
        .Select(e => (e.Frequency == 0 ? Math.Sqrt(0.125) : 0.5) * Math.Cos((2 * e.At + 1) * e.Frequency * Math.PI / 16)).ToArray();

    /// <summary>How bright each pixel is, a byte each.</summary>
    /// <param name="colorTransform">/ColorTransform of the picture's /DecodeParms.</param>
    /// <returns>Null when the JPEG is damaged or not one of <paramref name="components"/> (1, 3 or 4) of that size.</returns>
    public static byte[]? Brightness(byte[] jpeg, int width, int height, int components, int? colorTransform) =>
        Read(jpeg, width, height, components, decompressor =>
        {
            if (components == 3 && colorTransform == 0 && Marker(jpeg, JpegSegmentReader.App14, "Adobe"u8) == null)
                decompressor.Jpeg_color_space = J_COLOR_SPACE.JCS_RGB;
            // The library turns four colors only into CMYK.
            decompressor.Out_color_space = components == 4 ? J_COLOR_SPACE.JCS_CMYK : J_COLOR_SPACE.JCS_GRAYSCALE;
            decompressor.jpeg_start_decompress();
            var brightness = new byte[checked(width * height)];
            byte[][] row = [new byte[components == 4 ? width * 4 : width]];
            for (var y = 0; y < height; y++)
            {
                if (decompressor.jpeg_read_scanlines(row, 1) != 1) return null;
                if (components == 4) BrightnessOfCmyk(row[0], brightness.AsSpan(y * width, width));
                else row[0].CopyTo(brightness, y * width);
            }
            decompressor.jpeg_finish_decompress();
            return decompressor.Err.Num_warnings > 0 ? null : brightness;
        });

    /// <summary>
    /// Many CMYK JPEGs are stored inverted. As only differences count, half colors and half black does for both kinds.
    /// </summary>
    private static void BrightnessOfCmyk(byte[] row, Span<byte> brightness)
    {
        for (var x = 0; x < brightness.Length; x++)
            brightness[x] = (byte)((0.30 * row[4 * x] + 0.59 * row[4 * x + 1] + 0.11 * row[4 * x + 2] + row[4 * x + 3]) / 2);
    }

    /// <summary>The JPEG without what is in <paramref name="areas"/>, and without anything beside the picture.</summary>
    /// <returns>Null when it can't be done for certain.</returns>
    public static byte[]? Blank(byte[] jpeg, int width, int height, int components, IReadOnlyList<PixelBox> areas) =>
        Read(jpeg, width, height, components, decompressor =>
        {
            var blocks = decompressor.jpeg_read_coefficients();
            if (blocks == null || decompressor.Err.Num_warnings > 0) return null;
            var compressor = new jpeg_compress_struct();
            decompressor.jpeg_copy_critical_parameters(compressor);
            // Zero in gray, RGB and CMYK and, with neutral colors, in YCbCr and YCCK.
            var hasChroma = decompressor.Jpeg_color_space is J_COLOR_SPACE.JCS_YCbCr or J_COLOR_SPACE.JCS_YCCK;
            var parts = decompressor.Comp_info;
            int across = parts.Take(components).Max(c => c.H_samp_factor), down = parts.Take(components).Max(c => c.V_samp_factor);
            for (var i = 0; i < components; i++)
            {
                var part = parts[i];
                var steps = compressor.Quant_tbl_ptrs[part.Quant_tbl_no];
                var rows = blocks[i].Access(0, part.Height_in_blocks);
                Blank(rows, part.Width_in_blocks, steps, hasChroma && i is 1 or 2 ? 0 : -128, areas.Select(a => new PixelBox(
                    a.Left * part.H_samp_factor / across, a.Top * part.V_samp_factor / down,
                    Up(a.Right * part.H_samp_factor, across), Up(a.Bottom * part.V_samp_factor, down))).ToList());
            }

            var result = Write(jpeg, compressor, blocks);
            return Holds(result, blocks, width, height, components) ? result : null;
        });

    private static int Up(int value, int by) => (value + by - 1) / by;

    private static void Blank(JBLOCK[][] rows, int columns, JQUANT_TBL steps, int color, List<PixelBox> areas)
    {
        var covered = new Dictionary<(int Row, int Column), bool[]>();
        foreach (var area in areas)
            for (var y = area.Top; y < Math.Min(area.Bottom, rows.Length * Side); y++)
                for (var x = area.Left; x < Math.Min(area.Right, columns * Side); x++)
                {
                    var place = (y / Side, x / Side);
                    if (!covered.TryGetValue(place, out var samples)) covered[place] = samples = new bool[Samples];
                    samples[y % Side * Side + x % Side] = true;
                }

        foreach (var ((row, column), samples) in covered)
        {
            var block = rows[row][column];
            if (Array.TrueForAll(samples, s => s))
            {
                for (var k = 1; k < Samples; k++) block[k] = 0;
                block[0] = Step(color * Side, steps[0]);
                continue;
            }
            var values = Transform(Enumerable.Range(0, Samples).Select(k => (double)block[k] * steps[k]).ToArray(), toSamples: true);
            // The mean of what stays: a black edge would smear into it.
            var mean = values.Where((_, k) => !samples[k]).Average();
            for (var k = 0; k < Samples; k++)
                if (samples[k]) values[k] = mean;
            values = Transform(values, toSamples: false);
            for (var k = 0; k < Samples; k++) block[k] = Step(values[k], steps[k]);
        }
    }

    // 10 bits and a sign are what a JPEG of 8-bit samples can hold.
    private static short Step(double value, int step) => (short)Math.Clamp(Math.Round(value / Math.Max(1, step)), -1023, 1023);

    /// <summary>The cosine transform of a block, one way or the other.</summary>
    private static double[] Transform(double[] from, bool toSamples)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            // Rows, turned over; the second pass does the columns and turns them back.
            var to = new double[Samples];
            for (var row = 0; row < Side; row++)
                for (var k = 0; k < Side; k++)
                {
                    double sum = 0;
                    for (var n = 0; n < Side; n++)
                        sum += from[row * Side + n] * (toSamples ? Cosines[n * Side + k] : Cosines[k * Side + n]);
                    to[k * Side + row] = sum;
                }
            from = to;
        }
        return from;
    }

    private static byte[] Write(byte[] original, jpeg_compress_struct compressor, jvirt_array<JBLOCK>[] blocks)
    {
        using var output = new MemoryStream();
        compressor.jpeg_stdio_dest(output);
        compressor.Optimize_coding = true;
        // The markers tell how the colors are meant, so there are the same ones, written new: a JFIF one can hold a small
        // copy of the picture.
        compressor.Write_JFIF_header = Marker(original, JpegSegmentReader.App0, "JFIF\0"u8) != null;
        compressor.Write_Adobe_marker = false;
        compressor.jpeg_write_coefficients(blocks);
        if (Marker(original, JpegSegmentReader.App14, "Adobe"u8) is { Length: >= 12 } adobe)
            compressor.jpeg_write_marker(JpegSegmentReader.App14, adobe[..12]);
        compressor.jpeg_finish_compress();
        return output.ToArray();
    }

    /// <summary>Whether a JPEG holds these numbers and no others.</summary>
    private static bool Holds(byte[] jpeg, jvirt_array<JBLOCK>[] blocks, int width, int height, int components) =>
        Read(jpeg, width, height, components, decompressor =>
        {
            var written = decompressor.jpeg_read_coefficients();
            if (written == null || decompressor.Err.Num_warnings > 0) return null;
            for (var i = 0; i < components; i++)
            {
                var (rows, columns) = (decompressor.Comp_info[i].Height_in_blocks, decompressor.Comp_info[i].Width_in_blocks);
                var (wanted, found) = (blocks[i].Access(0, rows), written[i].Access(0, rows));
                for (var row = 0; row < rows; row++)
                    for (var column = 0; column < columns; column++)
                        for (var k = 0; k < Samples; k++)
                            if (wanted[row][column][k] != found[row][column][k]) return null;
            }
            return jpeg;
        }) != null;

    private static byte[]? Marker(byte[] jpeg, byte marker, ReadOnlySpan<byte> start)
    {
        var reader = new JpegSegmentReader(jpeg);
        while (reader.Read())
            if (reader.Marker == marker && reader.Payload.StartsWith(start)) return reader.Payload.ToArray();
        return null;
    }

    private static byte[]? Read(byte[] jpeg, int width, int height, int components, Func<jpeg_decompress_struct, byte[]?> read)
    {
        // The numbers take two bytes each, and as much again around them.
        if (components is not (1 or 3 or 4) || (long)width * height * components * 4 > StreamDecodeLimits.MaxDecompressedBytes) return null;
        var decompressor = new jpeg_decompress_struct();
        try
        {
            var scans = 0;
            var segments = new JpegSegmentReader(jpeg);
            while (segments.Read())
                if (segments.Marker == JpegSegmentReader.Sos && ++scans > MaxScans) return null;

            using var input = new MemoryStream(jpeg, writable: false);
            decompressor.jpeg_stdio_src(input);
            decompressor.jpeg_read_header(true);
            return decompressor.Image_width == width && decompressor.Image_height == height
                && decompressor.Num_components == components && decompressor.Data_precision == 8 ? read(decompressor) : null;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;    // the picture goes whole
        }
        finally
        {
            decompressor.jpeg_destroy();
        }
    }
}
