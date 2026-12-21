namespace Excise.Core.ColorSpaces;

/// <summary>
/// Minimal ICC v2 evaluator for renderer preview. Supports matrix/TRC RGB
/// profiles and lut16 (mft2) A2B printer profiles, which covers the PDF/X
/// ICC profiles in the print conformance corpus without introducing a native
/// color-management dependency.
/// </summary>
internal sealed class PdfIccProfile
{
    private readonly string _colorSpace;
    private readonly string _pcs;
    private readonly MatrixProfile? _matrixProfile;

    // Indexed by ICC tag number: [0] perceptual (A2B0/B2A0), [1] media-relative
    // colorimetric (A2B1/B2A1), [2] saturation (A2B2/B2A2). Only [0] is required.
    private readonly Lut16Profile?[] _aToBLut16Profiles;
    private readonly Lut16Profile?[] _bToALut16Profiles;
    private readonly Xyz _mediaWhitePoint;
    private readonly string _deviceClass;
    private (double X, double Y, double Z)? _blackPoint;
    // Read on every conversion, from parallel image decodes too: lock-free reads.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<IccCacheKey, (double R, double G, double B)> _cache = new();
    private int _cacheCount;

    private const int MaxCacheEntries = 8192;
    private static readonly double[] D50WhitePoint = { 0.96422, 1.0, 0.82521 };

    private PdfIccProfile(
        string colorSpace,
        string pcs,
        MatrixProfile? matrixProfile,
        Lut16Profile?[] aToBLut16Profiles,
        Lut16Profile?[] bToALut16Profiles,
        Xyz mediaWhitePoint,
        string deviceClass)
    {
        _deviceClass = deviceClass;
        _colorSpace = colorSpace;
        _pcs = pcs;
        _matrixProfile = matrixProfile;
        _aToBLut16Profiles = aToBLut16Profiles;
        _bToALut16Profiles = bToALut16Profiles;
        _mediaWhitePoint = mediaWhitePoint;
    }

    public static PdfIccProfile? TryParse(byte[] data)
    {
        try
        {
            if (data.Length < 132 || ReadUInt32(data, 0) > data.Length)
                return null;

            var deviceClass = ReadSignature(data, 12);
            var colorSpace = ReadSignature(data, 16);
            // §6.4.2 (ICC.1:2004): the header's PCS field is bytes 20-23,
            // right after the 16-byte data-colour-space field this file
            // already read. A lut16 (mft2) A2B tag's CLUT output is encoded
            // per THIS field -- 'Lab ' or 'XYZ ' use different 16-bit
            // encodings (#1424). Getting it wrong silently reinterprets one
            // as the other rather than failing to parse.
            var pcs = ReadSignature(data, 20);
            var tagCount = (int)ReadUInt32(data, 128);
            if (tagCount < 0 || 132 + tagCount * 12 > data.Length)
                return null;

            var tags = new Dictionary<string, (int Offset, int Size)>(StringComparer.Ordinal);
            for (var i = 0; i < tagCount; i++)
            {
                var offset = 132 + i * 12;
                var signature = ReadSignature(data, offset);
                var tagOffset = checked((int)ReadUInt32(data, offset + 4));
                var tagSize = checked((int)ReadUInt32(data, offset + 8));
                if (tagOffset >= 0 && tagSize >= 0 && tagOffset + tagSize <= data.Length)
                    tags[signature] = (tagOffset, tagSize);
            }

            // ICC.1 §9.2.47 mediaWhitePointTag: the absolute-colorimetric
            // intent rescales media-relative PCS values by it. Absent, the
            // media white is the PCS white and the rescale is the identity.
            var mediaWhitePoint = TryReadXyzTag(data, tags, "wtpt", out var wtpt) && wtpt.Y > 0
                ? wtpt
                : new Xyz(D50WhitePoint[0], D50WhitePoint[1], D50WhitePoint[2]);

            if (colorSpace == "RGB " &&
                TryParseMatrixProfile(data, tags, out var matrixProfile))
            {
                // Matrix/TRC RGB profiles are XYZ-PCS unconditionally by
                // construction (rXYZ/gXYZ/bXYZ ARE the device-to-XYZ(D50)
                // matrix) -- the header's PCS field doesn't govern this path.
                // The matrix has no per-intent variants (ICC.1 §8.3.4.1).
                return new PdfIccProfile(colorSpace, "XYZ ", matrixProfile, new Lut16Profile?[3], new Lut16Profile?[3], mediaWhitePoint, deviceClass);
            }

            // Producers commonly point several intent tags at one table, so
            // each offset is parsed once.
            var parsedByOffset = new Dictionary<int, Lut16Profile?>();
            var aToB = ParseIntentTags(data, tags, "A2B", parsedByOffset);
            var bToA = ParseIntentTags(data, tags, "B2A", parsedByOffset);

            // A2B0 is the one required lookup table (ICC.1 §8.3); a profile
            // without a readable one is not used, as before.
            if (aToB[0] != null)
                return new PdfIccProfile(colorSpace, pcs, null, aToB, bToA, mediaWhitePoint, deviceClass);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }

        return null;
    }

    /// <summary>
    /// True when the profile's data colour space (header bytes 16-19) is CMYK, that is,
    /// when it can interpret four DeviceCMYK numbers. An RGB or gray profile reads the
    /// same numbers as something else entirely.
    /// </summary>
    public bool IsCmyk => _colorSpace == "CMYK";

    /// <summary>The number of colour components of the profile's data colour space, 0 when not grey, RGB or CMYK.</summary>
    public int DataComponents => _colorSpace switch
    {
        "GRAY" => 1,
        "RGB " => 3,
        "CMYK" => 4,
        _ => 0,
    };

    public (double R, double G, double B)? ToRgb(double[] values)
        => ToRgb(values, PdfRenderingIntent.RelativeColorimetric);

    public (double R, double G, double B)? ToRgb(double[] values, PdfRenderingIntent intent)
    {
        if (values.Length == 0)
            return null;

        var key = CreateCacheKey(values, intent);
        if (_cache.TryGetValue(key, out var cached))
            return cached;

        (double R, double G, double B)? color = null;
        if (ToPcsLab(values, intent) is { } lab)
        {
            var xyz = LabD50ToXyz(lab.L, lab.A, lab.B);
            // The sRGB end of this conversion has its black at PCS zero.
            if (UsesBlackPointCompensation(intent))
                xyz = CompensateBlackPoint(xyz, BlackPoint, default);
            var adapted = AdaptD50ToD65(xyz.X, xyz.Y, xyz.Z);
            color = XyzD65ToSrgb(adapted.X, adapted.Y, adapted.Z);
        }

        if (color.HasValue)
        {
            if (Volatile.Read(ref _cacheCount) < MaxCacheEntries && _cache.TryAdd(key, color.Value))
                Interlocked.Increment(ref _cacheCount);
        }

        return color;
    }

    public (double R, double G, double B)? ToOutputIntentPreviewRgb(double[] values, PdfIccProfile? outputIntent)
        => ToOutputIntentPreviewRgb(values, outputIntent, PdfRenderingIntent.RelativeColorimetric);

    /// <summary>
    /// Proofs <paramref name="values"/> into the OutputIntent's device space with
    /// <paramref name="intent"/>, then draws that device colour. The second leg,
    /// device to screen, is a preview of the printed result and uses the
    /// media-relative intent whatever the first leg used, so an absolute-colorimetric
    /// paper simulation is not undone by a second white-point rescale.
    /// </summary>
    public (double R, double G, double B)? ToOutputIntentPreviewRgb(
        double[] values,
        PdfIccProfile? outputIntent,
        PdfRenderingIntent intent)
    {
        if (outputIntent == null)
            return ToRgb(values, intent);

        var lab = ToPcsLab(values, intent);
        if (lab == null)
            return ToRgb(values, intent);

        if (UsesBlackPointCompensation(intent))
        {
            var xyz = LabD50ToXyz(lab.Value.L, lab.Value.A, lab.Value.B);
            xyz = CompensateBlackPoint(xyz, BlackPoint, outputIntent.BlackPoint);
            lab = XyzD50ToLab(xyz.X, xyz.Y, xyz.Z);
        }

        var outputValues = outputIntent.FromPcsLab(lab.Value.L, lab.Value.A, lab.Value.B, intent);
        if (outputValues == null)
            return ToRgb(values, intent);

        // The proofed values are in the OutputIntent's own device space, so they are
        // drawn back through that profile, whatever the source: through the generic
        // DeviceCMYK (SWOP) table an sRGB green on GWG133 went 26 levels toward blue
        // (#2219), and GWG132's ISO Coated green 23 levels toward blue (#2224). #2219
        // kept CMYK sources on SWOP because through the OutputIntent with the
        // perceptual tables GWG132 was as far off; with the relative colorimetric
        // tables and black point compensation it lands on mutool and Ghostscript.
        return outputValues.Length switch
        {
            >= 4 when outputIntent.ToRgb(outputValues, SecondLegIntent(intent)) is { } proofed => proofed,
            >= 4 => PdfColorConverter.DeviceCmykToRgb(
                outputValues[0],
                outputValues[1],
                outputValues[2],
                outputValues[3]),
            >= 3 => (outputValues[0], outputValues[1], outputValues[2]),
            >= 1 => (outputValues[0], outputValues[0], outputValues[0]),
            _ => ToRgb(values, intent)
        };
    }

    /// <summary>
    /// ISO 32000-2 §8.6.5.9: with <c>UseBlackPtComp</c> at its initial value, Default,
    /// whether to compensate is the processor's choice, and never for absolute
    /// colorimetric. excise compensates relative colorimetric conversions, as mutool and
    /// Ghostscript do: without it ISO Coated v2 green drew 10 levels too light and blue
    /// against both on GWG132 and GWG133 (#2224). The perceptual and saturation tables of
    /// a v2 profile already map device black to PCS black, and are left as they are.
    /// </summary>
    private static bool UsesBlackPointCompensation(PdfRenderingIntent intent)
        => intent == PdfRenderingIntent.RelativeColorimetric;

    /// <summary>
    /// ISO 18619 black point compensation in PCS XYZ: a per-component linear map that
    /// keeps the D50 white and takes <paramref name="source"/> black to
    /// <paramref name="destination"/> black.
    /// </summary>
    private static (double X, double Y, double Z) CompensateBlackPoint(
        (double X, double Y, double Z) xyz,
        (double X, double Y, double Z) source,
        (double X, double Y, double Z) destination)
        => (
            CompensateComponent(xyz.X, source.X, destination.X, D50WhitePoint[0]),
            CompensateComponent(xyz.Y, source.Y, destination.Y, D50WhitePoint[1]),
            CompensateComponent(xyz.Z, source.Z, destination.Z, D50WhitePoint[2]));

    private static double CompensateComponent(double value, double sourceBlack, double destinationBlack, double white)
    {
        var range = white - sourceBlack;
        if (range <= 1e-9)
            return value;
        return destinationBlack + (value - sourceBlack) * (white - destinationBlack) / range;
    }

    /// <summary>
    /// The media-relative black point (PCS XYZ) this profile's colorimetric tables reach,
    /// detected from the profile itself as ISO 18619 describes:
    /// <list type="bullet">
    /// <item>A CMYK output profile: PCS black sent through the perceptual B2A0 table and back
    /// through the colorimetric A2B1, which discounts the press's ink limit.</item>
    /// <item>Otherwise: the device's darkest colour (CMYK 100 % on all inks, RGB or gray 0)
    /// through the colorimetric table.</item>
    /// </list>
    /// Either way L* is capped at 50 and a*, b* are zeroed, so a broken table cannot turn
    /// compensation into a colour cast. A matrix/TRC profile's black is PCS zero.
    /// </summary>
    private (double X, double Y, double Z) BlackPoint => _blackPoint ??= DetectBlackPoint();

    private (double X, double Y, double Z) DetectBlackPoint()
    {
        if (_matrixProfile != null)
            return default;

        (double L, double A, double B)? lab = null;
        if (_colorSpace == "CMYK" && _deviceClass == "prtr" &&
            FromPcsLab(0, 0, 0, PdfRenderingIntent.Perceptual) is { } perceptualBlack)
        {
            lab = ToMediaRelativePcsLab(perceptualBlack, PdfRenderingIntent.RelativeColorimetric);
        }

        if (lab == null && SelectTable(_aToBLut16Profiles, PdfRenderingIntent.RelativeColorimetric) is { } aToB)
        {
            var darkest = new double[aToB.InputChannels];
            if (_colorSpace == "CMYK")
                Array.Fill(darkest, 1.0);
            lab = ToMediaRelativePcsLab(darkest, PdfRenderingIntent.RelativeColorimetric);
        }

        if (lab is not { } black)
            return default;

        return LabD50ToXyz(Math.Clamp(black.L, 0, 50), 0, 0);
    }

    private static PdfRenderingIntent SecondLegIntent(PdfRenderingIntent intent)
        => intent == PdfRenderingIntent.AbsoluteColorimetric ? PdfRenderingIntent.RelativeColorimetric : intent;

    /// <summary>
    /// ICC.1 tag number for <paramref name="intent"/>: 0 perceptual, 1 colorimetric
    /// (both colorimetric intents share the media-relative table; absolute differs only
    /// by the media-white rescale), 2 saturation.
    /// </summary>
    internal static int TagIndex(PdfRenderingIntent intent) => intent switch
    {
        PdfRenderingIntent.Perceptual => 0,
        PdfRenderingIntent.Saturation => 2,
        _ => 1,
    };

    /// <summary>
    /// The table for <paramref name="intent"/>, falling back to the perceptual tag 0
    /// when the profile lacks it (ICC.1 §8.3: A2B1/A2B2 and B2A1/B2A2 are optional, and
    /// tag 0 is used in their place).
    /// </summary>
    private static Lut16Profile? SelectTable(Lut16Profile?[] tables, PdfRenderingIntent intent)
        => tables[TagIndex(intent)] ?? tables[0];

    internal (double L, double A, double B)? ToPcsLab(double[] values)
        => ToPcsLab(values, PdfRenderingIntent.RelativeColorimetric);

    internal (double L, double A, double B)? ToPcsLab(double[] values, PdfRenderingIntent intent)
    {
        var lab = ToMediaRelativePcsLab(values, intent);
        if (lab is not { } relative || intent != PdfRenderingIntent.AbsoluteColorimetric)
            return lab;

        // ICC.1 Annex D (absolute colorimetric): X_abs = (X_mw / X_D50) * X_rel, per component.
        var xyz = LabD50ToXyz(relative.L, relative.A, relative.B);
        return XyzD50ToLab(
            xyz.X * _mediaWhitePoint.X / D50WhitePoint[0],
            xyz.Y * _mediaWhitePoint.Y / D50WhitePoint[1],
            xyz.Z * _mediaWhitePoint.Z / D50WhitePoint[2]);
    }

    private (double L, double A, double B)? ToMediaRelativePcsLab(double[] values, PdfRenderingIntent intent)
    {
        if (_matrixProfile is { } matrixProfile && _colorSpace == "RGB " && values.Length >= 3)
        {
            var xyz = EvaluateMatrixProfileToXyzD50(matrixProfile, values[0], values[1], values[2]);
            return XyzD50ToLab(xyz.X, xyz.Y, xyz.Z);
        }

        if (SelectTable(_aToBLut16Profiles, intent) is { } aToB && values.Length >= aToB.InputChannels)
        {
            var output = EvaluateLut16(aToB, values);
            if (output.Length >= 3)
            {
                // #1424: a lut16 A2B tag's CLUT output is encoded per the
                // profile's OWN PCS, not always Lab. An XYZ-PCS profile's
                // output decoded as Lab produces a completely different
                // (and wrong) colour -- confirmed against littleCMS on a
                // real FOGRA CMYK profile: decoding as Lab put a red logo
                // at RGB(7,12,118); decoding the identical CLUT output as
                // XYZ matched littleCMS to a couple of units.
                if (_pcs == "XYZ ")
                {
                    var xyz = DecodeIccXyz(output[0], output[1], output[2]);
                    return XyzD50ToLab(xyz.X, xyz.Y, xyz.Z);
                }
                return aToB.EightBit
                    ? DecodeIccLab8(output[0], output[1], output[2])
                    : DecodeIccLab(output[0], output[1], output[2]);
            }
        }

        return null;
    }

    internal double[]? FromPcsLab(double l, double a, double b)
        => FromPcsLab(l, a, b, PdfRenderingIntent.RelativeColorimetric);

    internal double[]? FromPcsLab(double l, double a, double b, PdfRenderingIntent intent)
    {
        if (SelectTable(_bToALut16Profiles, intent) is not { InputChannels: >= 3 } bToA)
            return null;

        if (intent == PdfRenderingIntent.AbsoluteColorimetric)
        {
            // Inverse of the ToPcsLab rescale: absolute PCS to this profile's media-relative PCS.
            var absolute = LabD50ToXyz(l, a, b);
            (l, a, b) = XyzD50ToLab(
                absolute.X * D50WhitePoint[0] / _mediaWhitePoint.X,
                absolute.Y * D50WhitePoint[1] / _mediaWhitePoint.Y,
                absolute.Z * D50WhitePoint[2] / _mediaWhitePoint.Z);
        }

        if (_pcs == "XYZ ")
        {
            var xyz = LabD50ToXyz(l, a, b);
            var encoded = EncodeIccXyz(xyz.X, xyz.Y, xyz.Z);
            return EvaluateLut16(bToA, new[] { encoded.X, encoded.Y, encoded.Z });
        }

        var lab = bToA.EightBit ? EncodeIccLab8(l, a, b) : EncodeIccLab(l, a, b);
        return EvaluateLut16(bToA, new[] { lab.L, lab.A, lab.B });
    }

    private static bool TryParseMatrixProfile(
        byte[] data,
        Dictionary<string, (int Offset, int Size)> tags,
        out MatrixProfile profile)
    {
        profile = default;
        if (!TryReadXyzTag(data, tags, "rXYZ", out var r) ||
            !TryReadXyzTag(data, tags, "gXYZ", out var g) ||
            !TryReadXyzTag(data, tags, "bXYZ", out var b))
        {
            return false;
        }

        if (!TryReadCurveTag(data, tags, "rTRC", out var rCurve) ||
            !TryReadCurveTag(data, tags, "gTRC", out var gCurve) ||
            !TryReadCurveTag(data, tags, "bTRC", out var bCurve))
        {
            return false;
        }

        profile = new MatrixProfile(r, g, b, rCurve, gCurve, bCurve);
        return true;
    }

    private static Lut16Profile?[] ParseIntentTags(
        byte[] data,
        Dictionary<string, (int Offset, int Size)> tags,
        string prefix,
        Dictionary<int, Lut16Profile?> parsedByOffset)
    {
        var tables = new Lut16Profile?[3];
        for (var i = 0; i < tables.Length; i++)
        {
            if (!tags.TryGetValue(prefix + i, out var tag))
                continue;

            // A tag that is present but not a readable lut16 (a v4 mAB/mBA, a lut8)
            // is treated as missing, so the tag-0 fallback applies to it too.
            if (!parsedByOffset.TryGetValue(tag.Offset, out var parsed))
            {
                parsed = TryParseLut16Profile(data, tag.Offset, tag.Size, out var lut16) ? lut16
                    : TryParseLut8Profile(data, tag.Offset, tag.Size, out var lut8) ? lut8
                    : null;
                parsedByOffset[tag.Offset] = parsed;
            }

            tables[i] = parsed;
        }

        return tables;
    }

    private static bool TryParseLut16Profile(byte[] data, int offset, int size, out Lut16Profile profile)
    {
        profile = default!;
        if (size < 52 || offset + size > data.Length || ReadSignature(data, offset) != "mft2")
            return false;

        var inputChannels = data[offset + 8];
        var outputChannels = data[offset + 9];
        var gridPoints = data[offset + 10];
        if (inputChannels <= 0 || outputChannels <= 0 || gridPoints <= 1)
            return false;

        var inputEntries = ReadUInt16(data, offset + 48);
        var outputEntries = ReadUInt16(data, offset + 50);
        if (inputEntries <= 1 || outputEntries <= 1)
            return false;

        var cursor = offset + 52;
        var inputTables = new ushort[inputChannels][];
        for (var c = 0; c < inputChannels; c++)
        {
            inputTables[c] = ReadUInt16Table(data, cursor, inputEntries);
            cursor += inputEntries * 2;
        }

        var clutEntries = 1;
        for (var i = 0; i < inputChannels; i++)
            clutEntries = checked(clutEntries * gridPoints);
        var clut = ReadUInt16Table(data, cursor, checked(clutEntries * outputChannels));
        cursor += clut.Length * 2;

        var outputTables = new ushort[outputChannels][];
        for (var c = 0; c < outputChannels; c++)
        {
            outputTables[c] = ReadUInt16Table(data, cursor, outputEntries);
            cursor += outputEntries * 2;
        }

        profile = new Lut16Profile(
            inputChannels,
            outputChannels,
            gridPoints,
            inputTables,
            clut,
            outputTables);
        return true;
    }

    /// <summary>
    /// lut8Type ('mft1', ICC.1 §10.9): the lut16 layout with 256-entry 8-bit input and output
    /// tables and an 8-bit CLUT. Widened to 16 bits (x 257) so one evaluator serves both; the
    /// PCS Lab encoding differs and is chosen by <see cref="Lut16Profile.EightBit"/>. Press
    /// profiles commonly carry their B2A tables in this form; without it a profile had no
    /// way back from PCS, so it could neither proof nor give its ink-limited black (#2224).
    /// </summary>
    private static bool TryParseLut8Profile(byte[] data, int offset, int size, out Lut16Profile profile)
    {
        profile = default!;
        if (size < 48 || offset + size > data.Length || ReadSignature(data, offset) != "mft1")
            return false;

        var inputChannels = data[offset + 8];
        var outputChannels = data[offset + 9];
        var gridPoints = data[offset + 10];
        if (inputChannels <= 0 || outputChannels <= 0 || gridPoints <= 1)
            return false;

        var clutEntries = 1;
        for (var i = 0; i < inputChannels; i++)
            clutEntries = checked(clutEntries * gridPoints);
        var needed = checked(48 + inputChannels * 256 + clutEntries * outputChannels + outputChannels * 256);
        if (needed > size)
            return false;

        var cursor = offset + 48;
        ushort[] Widen(int count)
        {
            var table = new ushort[count];
            for (var i = 0; i < count; i++)
                table[i] = (ushort)(data[cursor + i] * 257);
            cursor += count;
            return table;
        }

        var inputTables = new ushort[inputChannels][];
        for (var c = 0; c < inputChannels; c++)
            inputTables[c] = Widen(256);
        var clut = Widen(clutEntries * outputChannels);
        var outputTables = new ushort[outputChannels][];
        for (var c = 0; c < outputChannels; c++)
            outputTables[c] = Widen(256);

        profile = new Lut16Profile(inputChannels, outputChannels, gridPoints, inputTables, clut, outputTables)
        {
            EightBit = true,
        };
        return true;
    }

    private static (double X, double Y, double Z) EvaluateMatrixProfileToXyzD50(
        MatrixProfile profile,
        double red,
        double green,
        double blue)
    {
        var r = profile.RedCurve.Evaluate(Math.Clamp(red, 0, 1));
        var g = profile.GreenCurve.Evaluate(Math.Clamp(green, 0, 1));
        var b = profile.BlueCurve.Evaluate(Math.Clamp(blue, 0, 1));

        var x = profile.Red.X * r + profile.Green.X * g + profile.Blue.X * b;
        var y = profile.Red.Y * r + profile.Green.Y * g + profile.Blue.Y * b;
        var z = profile.Red.Z * r + profile.Green.Z * g + profile.Blue.Z * b;
        return (x, y, z);
    }

    private static double[] EvaluateLut16(Lut16Profile profile, double[] values)
    {
        Span<double> input = stackalloc double[profile.InputChannels];
        for (var c = 0; c < profile.InputChannels; c++)
            input[c] = InterpolateTable(profile.InputTables[c], Math.Clamp(values[c], 0, 1));

        Span<double> clutOutput = stackalloc double[profile.OutputChannels];
        InterpolateClut(profile, input, clutOutput);

        Span<double> output = stackalloc double[profile.OutputChannels];
        for (var c = 0; c < profile.OutputChannels; c++)
            output[c] = InterpolateTable(profile.OutputTables[c], clutOutput[c]);

        return output.ToArray();
    }

    private static void InterpolateClut(Lut16Profile profile, ReadOnlySpan<double> input, Span<double> output)
    {
        Span<int> low = stackalloc int[profile.InputChannels];
        Span<double> fraction = stackalloc double[profile.InputChannels];
        for (var c = 0; c < profile.InputChannels; c++)
        {
            var position = Math.Clamp(input[c], 0, 1) * (profile.GridPoints - 1);
            low[c] = Math.Clamp((int)Math.Floor(position), 0, profile.GridPoints - 2);
            fraction[c] = position - low[c];
        }

        output.Clear();
        var corners = 1 << profile.InputChannels;
        for (var corner = 0; corner < corners; corner++)
        {
            var weight = 1.0;
            var clutIndex = 0;
            for (var c = 0; c < profile.InputChannels; c++)
            {
                var high = ((corner >> c) & 1) != 0;
                var coord = low[c] + (high ? 1 : 0);
                weight *= high ? fraction[c] : 1 - fraction[c];
                clutIndex = clutIndex * profile.GridPoints + coord;
            }

            var offset = clutIndex * profile.OutputChannels;
            for (var c = 0; c < profile.OutputChannels; c++)
                output[c] += weight * (profile.Clut[offset + c] / 65535.0);
        }
    }

    private static double InterpolateTable(ushort[] table, double value)
    {
        value = Math.Clamp(value, 0, 1);
        var position = value * (table.Length - 1);
        var lower = Math.Clamp((int)Math.Floor(position), 0, table.Length - 1);
        var upper = Math.Min(table.Length - 1, lower + 1);
        var fraction = position - lower;
        return ((table[lower] * (1 - fraction)) + (table[upper] * fraction)) / 65535.0;
    }

    /// <summary>
    /// The legacy 16-bit PCS Lab encoding a lut16 (mft2) tag uses, in ICC v2 and still in
    /// v4 (ICC.1:2010 §10.10): L* 100 at 0xFF00, a* and b* zero at 0x8000, one unit per 256.
    /// The table values arrive normalised by 65535. Reading them as the v4 8-bit-style
    /// encoding (L* 100 at 0xFFFF, a* zero at 0x807F) put L* 0.4 low and a*, b* half a unit
    /// off, which moved neutrals off grey (#2224).
    /// </summary>
    private static (double L, double A, double B) DecodeIccLab(double l, double a, double b)
        => (
            l * 65535.0 / 65280.0 * 100.0,
            a * 65535.0 / 256.0 - 128.0,
            b * 65535.0 / 256.0 - 128.0);

    /// <summary>
    /// The 8-bit PCS Lab encoding of a lut8 (mft1) tag (ICC.1 §6.3.4.2): L* 0-100 over 0-255,
    /// a* and b* offset by 128, one unit per step. Normalised by 255, as the widened tables are.
    /// </summary>
    private static (double L, double A, double B) DecodeIccLab8(double l, double a, double b)
        => (l * 100.0, a * 255.0 - 128.0, b * 255.0 - 128.0);

    private static (double L, double A, double B) EncodeIccLab8(double l, double a, double b)
        => (
            Math.Clamp(l / 100.0, 0, 1),
            Math.Clamp((a + 128.0) / 255.0, 0, 1),
            Math.Clamp((b + 128.0) / 255.0, 0, 1));

    /// <summary>Inverse of <see cref="DecodeIccLab"/>, clamped to the table's [0,1] input domain.</summary>
    private static (double L, double A, double B) EncodeIccLab(double l, double a, double b)
        => (
            Math.Clamp(l / 100.0 * 65280.0 / 65535.0, 0, 1),
            Math.Clamp((a + 128.0) * 256.0 / 65535.0, 0, 1),
            Math.Clamp((b + 128.0) * 256.0 / 65535.0, 0, 1));

    /// <summary>
    /// ICC v2 §6.5.3 "u1Fixed15Number" PCSXYZ encoding used inside lut16
    /// (mft2) tags when the profile's PCS is XYZ: 1.0 in XYZ maps to 0x8000
    /// (32768), and the 16-bit table entries this class already normalizes
    /// to [0,1] via /65535.0 (<see cref="InterpolateTable"/>) need one more
    /// factor to recover the actual XYZ value. Not the D50White-relative Lab
    /// encoding <see cref="DecodeIccLab"/> handles -- a different PCS uses a
    /// different wire format, not just different units (#1424).
    /// </summary>
    private static (double X, double Y, double Z) DecodeIccXyz(double x, double y, double z)
        => (
            x * 65535.0 / 32768.0,
            y * 65535.0 / 32768.0,
            z * 65535.0 / 32768.0);

    /// <summary>Inverse of <see cref="DecodeIccXyz"/>, clamped to the table's [0,1] input domain.</summary>
    private static (double X, double Y, double Z) EncodeIccXyz(double x, double y, double z)
        => (
            Math.Clamp(x * 32768.0 / 65535.0, 0, 1),
            Math.Clamp(y * 32768.0 / 65535.0, 0, 1),
            Math.Clamp(z * 32768.0 / 65535.0, 0, 1));

    private static (double X, double Y, double Z) LabD50ToXyz(double l, double a, double b)
    {
        var fy = (l + 16) / 116.0;
        var fx = a / 500.0 + fy;
        var fz = fy - b / 200.0;
        return (
            D50WhitePoint[0] * Fcube(fx),
            D50WhitePoint[1] * Fcube(fy),
            D50WhitePoint[2] * Fcube(fz));
    }

    private static (double L, double A, double B) XyzD50ToLab(double x, double y, double z)
    {
        var fx = LabF(x / D50WhitePoint[0]);
        var fy = LabF(y / D50WhitePoint[1]);
        var fz = LabF(z / D50WhitePoint[2]);
        return (
            116.0 * fy - 16.0,
            500.0 * (fx - fy),
            200.0 * (fy - fz));
    }

    private static double LabF(double t)
        => t > 0.008856 ? Math.Pow(t, 1.0 / 3.0) : 7.787 * t + 16.0 / 116.0;

    private static double Fcube(double t)
        => t > 0.206897 ? t * t * t : (t - 16.0 / 116) / 7.787;

    private static (double X, double Y, double Z) AdaptD50ToD65(double x, double y, double z)
    {
        // Bradford D50 -> D65.
        return (
             0.9555766 * x - 0.0230393 * y + 0.0631636 * z,
            -0.0282895 * x + 1.0099416 * y + 0.0210077 * z,
             0.0122982 * x - 0.0204830 * y + 1.3299098 * z);
    }

    private static (double R, double G, double B) XyzD65ToSrgb(double x, double y, double z)
    {
        double r = 3.2406 * x - 1.5372 * y - 0.4986 * z;
        double g = -0.9689 * x + 1.8758 * y + 0.0415 * z;
        double b = 0.0557 * x - 0.2040 * y + 1.0570 * z;
        return (EncodeSrgb(r), EncodeSrgb(g), EncodeSrgb(b));
    }

    private static double EncodeSrgb(double value)
    {
        value = Math.Clamp(value, 0, 1);
        return value <= 0.0031308
            ? 12.92 * value
            : 1.055 * Math.Pow(value, 1.0 / 2.4) - 0.055;
    }

    private static bool TryReadXyzTag(
        byte[] data,
        Dictionary<string, (int Offset, int Size)> tags,
        string tag,
        out Xyz xyz)
    {
        xyz = default;
        if (!tags.TryGetValue(tag, out var entry) ||
            entry.Size < 20 ||
            ReadSignature(data, entry.Offset) != "XYZ ")
        {
            return false;
        }

        xyz = new Xyz(
            ReadS15Fixed16(data, entry.Offset + 8),
            ReadS15Fixed16(data, entry.Offset + 12),
            ReadS15Fixed16(data, entry.Offset + 16));
        return true;
    }

    private static bool TryReadCurveTag(
        byte[] data,
        Dictionary<string, (int Offset, int Size)> tags,
        string tag,
        out ToneCurve curve)
    {
        curve = default;
        if (!tags.TryGetValue(tag, out var entry) ||
            entry.Size < 12 ||
            ReadSignature(data, entry.Offset) != "curv")
        {
            return false;
        }

        var count = (int)ReadUInt32(data, entry.Offset + 8);
        if (count == 0)
        {
            curve = ToneCurve.Linear;
            return true;
        }

        if (count == 1)
        {
            curve = ToneCurve.FromGamma(ReadUInt16(data, entry.Offset + 12) / 256.0);
            return true;
        }

        if (entry.Size < 12 + count * 2)
            return false;

        curve = ToneCurve.FromTable(ReadUInt16Table(data, entry.Offset + 12, count));
        return true;
    }

    private static ushort[] ReadUInt16Table(byte[] data, int offset, int count)
    {
        if (offset < 0 || count < 0 || offset + count * 2 > data.Length)
            throw new InvalidDataException("ICC table exceeds profile bounds.");

        var table = new ushort[count];
        for (var i = 0; i < count; i++)
            table[i] = ReadUInt16(data, offset + i * 2);
        return table;
    }

    private static ushort ReadUInt16(byte[] data, int offset)
        => (ushort)((data[offset] << 8) | data[offset + 1]);

    private static uint ReadUInt32(byte[] data, int offset)
        => (uint)((data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3]);

    private static double ReadS15Fixed16(byte[] data, int offset)
        => unchecked((int)ReadUInt32(data, offset)) / 65536.0;

    private static string ReadSignature(byte[] data, int offset)
        => System.Text.Encoding.ASCII.GetString(data, offset, 4);

    private static IccCacheKey CreateCacheKey(double[] values, PdfRenderingIntent intent)
        => new(
            intent,
            values.Length,
            values.Length > 0 ? Quantize(values[0]) : 0,
            values.Length > 1 ? Quantize(values[1]) : 0,
            values.Length > 2 ? Quantize(values[2]) : 0,
            values.Length > 3 ? Quantize(values[3]) : 0);

    private static int Quantize(double value)
        => (int)Math.Round(Math.Clamp(value, 0, 1) * 4095);

    private readonly record struct IccCacheKey(PdfRenderingIntent Intent, int Length, int V0, int V1, int V2, int V3);

    private readonly record struct Xyz(double X, double Y, double Z);

    private readonly record struct MatrixProfile(
        Xyz Red,
        Xyz Green,
        Xyz Blue,
        ToneCurve RedCurve,
        ToneCurve GreenCurve,
        ToneCurve BlueCurve);

    private sealed record Lut16Profile(
        int InputChannels,
        int OutputChannels,
        int GridPoints,
        ushort[][] InputTables,
        ushort[] Clut,
        ushort[][] OutputTables)
    {
        /// <summary>Read from a lut8 (mft1) tag: its PCS Lab uses the 8-bit encoding.</summary>
        public bool EightBit { get; init; }
    }

    private readonly record struct ToneCurve(double Gamma, ushort[]? Table)
    {
        public static ToneCurve Linear => new(1.0, null);

        public static ToneCurve FromGamma(double gamma) => new(gamma <= 0 ? 1.0 : gamma, null);

        public static ToneCurve FromTable(ushort[] table) => new(1.0, table);

        public double Evaluate(double value)
        {
            value = Math.Clamp(value, 0, 1);
            if (Table is not { Length: > 1 } table)
                return Math.Pow(value, Gamma);

            var position = value * (table.Length - 1);
            var lower = Math.Clamp((int)Math.Floor(position), 0, table.Length - 1);
            var upper = Math.Min(table.Length - 1, lower + 1);
            var fraction = position - lower;
            return ((table[lower] * (1 - fraction)) + (table[upper] * fraction)) / 65535.0;
        }
    }
}
