namespace Excise.Formats.DjVu;

/// <summary>What one file may ask for. DjVu files are untrusted, and a few bytes can describe a huge page.</summary>
internal static class DjVuLimits
{
    /// <summary>Pixels of a page's mask, which takes one bit each. An A0 sheet at 400 dots an inch has 250 million.</summary>
    public const long MaskPixels = 400_000_000;

    /// <summary>Pixels of a color layer, which takes about eight bytes each while it is decoded.</summary>
    public const long ColorPixels = 100_000_000;

    /// <summary>Pixels of all the shapes that one page or shared dictionary codes.</summary>
    public const long ShapePixels = 1_000_000_000;

    /// <summary>Bytes touched while placing shapes on one page.</summary>
    public const long PlacedBytes = 4_000_000_000;

    public const int ShapesPerDictionary = 2_000_000;

    public const int PlacedShapes = 4_000_000;

    /// <summary>Bytes that a compressed text, outline or directory may unpack to.</summary>
    public const int UnpackedBytes = 64 * 1024 * 1024;

    public const int Components = 100_000;

    public const int TextZones = 2_000_000;

    /// <summary>How deep components may include each other, and outlines and annotations may nest.</summary>
    public const int Depth = 32;

    /// <summary>
    /// Bytes a decoder may read past the end of its data. The format defines the missing bits as ones, and an
    /// encoder may leave some out, but a cut-off file would otherwise go on producing garbage.
    /// </summary>
    public const int BytesPastEnd = 256;
}
