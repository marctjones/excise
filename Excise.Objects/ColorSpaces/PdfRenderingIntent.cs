namespace Excise.Objects.ColorSpaces;

using Excise.Objects.Primitives;

/// <summary>
/// The rendering intents of ISO 32000-2 §8.6.5.8 Table 70.
/// <see cref="RelativeColorimetric"/> is the zero value because it is the
/// graphics state's initial value (§8.4.1 Table 52), so a default-initialised
/// state cannot start anywhere else (#2224).
/// </summary>
internal enum PdfRenderingIntent
{
    RelativeColorimetric = 0,
    AbsoluteColorimetric,
    Saturation,
    Perceptual,
}

/// <summary>
/// The one reading of a rendering-intent name, shared by the content-stream walker and the
/// renderer so the two cannot disagree on what <c>ri</c>, ExtGState <c>/RI</c> or an image's
/// <c>/Intent</c> selects (#2224).
/// </summary>
internal static class PdfRenderingIntents
{
    /// <summary>
    /// §8.6.5.8: "If a conforming reader does not recognise the specified name, it shall use
    /// the RelativeColorimetric intent by default." A missing name is treated the same way.
    /// </summary>
    public static PdfRenderingIntent FromName(string? name) => name switch
    {
        "AbsoluteColorimetric" => PdfRenderingIntent.AbsoluteColorimetric,
        "Saturation" => PdfRenderingIntent.Saturation,
        "Perceptual" => PdfRenderingIntent.Perceptual,
        _ => PdfRenderingIntent.RelativeColorimetric,
    };

    /// <summary>
    /// The intent an image XObject or inline image is drawn with: its own <c>/Intent</c>
    /// (§8.9.5 Table 87) when present, otherwise the graphics state's.
    /// </summary>
    public static PdfRenderingIntent ForImage(PdfDictionary image, PdfRenderingIntent current)
        => image.GetOptional("Intent") is PdfName name ? FromName(name.Value) : current;
}
