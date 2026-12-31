using Excise.Fonts;
using SkiaSharp;

namespace Excise.Rendering.Fonts;

/// <summary>
/// The Chinese, Japanese and Korean font in Excise's packages, for a computer that has none: a file of its
/// own, so that it costs nothing until a page needs it. The libraries come without it. It is one weight of one sans-serif design. Each language has a face of its own, with all
/// characters of the others too, in the shapes that language uses.
/// </summary>
internal static class BundledCjkFont
{
    /// <summary>Its faces, in the order of the file.</summary>
    internal enum Language { Japanese, Korean, SimplifiedChinese, TraditionalChinese }

    /// <summary>Finds the file: beside the program, or in the resources of a Mac app. Android sets its own.</summary>
    internal static Func<string> FindFile { get; set; } = () =>
    {
        const string name = "NotoSansCJK-Regular.ttc";
        var beside = Path.Combine(AppContext.BaseDirectory, "fonts", name);
        return File.Exists(beside) ? beside : Path.Combine(AppContext.BaseDirectory, "..", "Resources", "fonts", name);
    };

    // Loaded once each and never disposed, like the faces of BundledStandardFonts.
    private static readonly Lazy<SKTypeface?>[] Faces =
        [.. Enum.GetValues<Language>().Select(language => new Lazy<SKTypeface?>(() => Load(FindFile(), language)))];

    /// <summary>Null when there is no such file, or it can't be read.</summary>
    internal static SKTypeface? Load(string path, Language language)
    {
        if (!File.Exists(path))
            return null;
        lock (FontManagerLock.Instance)
        {
            var index = (int)language;
            if (SKTypeface.FromFile(path, index) is { } face)
                return face;
            // macOS Skia (CoreText) opens only face 0 of a collection. Take that face out
            // as a file of its own, the same way OFD and XPS already load a later face.
            if (index == 0)
                return null;
            var standalone = SfntWriter.FromCollection(File.ReadAllBytes(path), index);
            if (standalone is null)
                return null;
            using var data = SKData.CreateCopy(standalone);
            return SKTypeface.FromData(data);
        }
    }

    /// <summary>The face for the language, when the font is there.</summary>
    internal static SKTypeface? For(Language language)
    {
        // The lock first: a caller may hold it, and Load takes it too.
        lock (FontManagerLock.Instance)
            return Faces[(int)language].Value;
    }

    /// <summary>A face for a character that <paramref name="family"/> lacks: an installed one, else this one.</summary>
    internal static SKTypeface? InstalledOrBundled(string family, int codePoint)
    {
        lock (FontManagerLock.Instance)
        {
            return SKFontManager.Default.MatchCharacter(family, codePoint)
                ?? (For(Language.SimplifiedChinese) is { } face && face.ContainsGlyph(codePoint) ? face : null);
        }
    }
}
