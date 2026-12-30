using System.Collections.Concurrent;
using System.Text;
using Excise.Core.Fonts;
using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Keeps an edit from making a PDF/A file invalid (#2757). Call it with what was added: it embeds the standard
/// fonts the addition uses and gives plain RGB colours something to mean. What cannot be made valid costs the
/// file its PDF/A claim, since a claim that is not true is worse than none. A file that is not PDF/A is left as
/// it is, and what the file had before is never looked at.
/// </summary>
internal static class PdfAUpkeep
{
    /// <summary>Appearances nest, but not this deep unless they mean harm.</summary>
    private const int MaxDepth = 16;

    private static readonly ConcurrentDictionary<string, Face?> Faces = new(StringComparer.Ordinal);

    private sealed record Face(string Name, byte[] Program, PdfArray Widths, PdfDictionary Descriptor);

    /// <summary>An annotation that was added, or whose appearance was made again.</summary>
    public static void AnnotationAdded(PdfDocument document, PdfDictionary annotation)
    {
        if (!document.TargetsPdfA)
            return;
        var colors = Colors(document);
        var valid = !IsPart1(document)
            || (IsOne(document, annotation.GetOptional("CA")) && colors == 3); // Part 1 forbids transparency.
        foreach (var appearance in AnnotationAppearances.All(document, annotation))
            valid &= SettleForm(document, appearance.Stream, colors, 0);
        if (!valid)
            DropClaim(document);
    }

    /// <summary>An appearance drawn by the caller, before an annotation has it.</summary>
    public static void AppearanceAdded(PdfDocument document, PdfStream appearance)
    {
        if (document.TargetsPdfA && !SettleForm(document, appearance, Colors(document), 0))
            DropClaim(document);
    }

    /// <summary>Plain RGB or gray colours were added to the page's own content.</summary>
    public static void ColorsAdded(PdfDocument document, PdfPage page)
    {
        if (document.TargetsPdfA && Colors(document) != 3)
            DefineRgb(document, page.EnsureResources());
    }

    /// <summary>Embeds the font in place when it is one of the standard ones that a PDF/A file must not only name.</summary>
    public static void FontAdded(PdfDocument document, PdfDictionary font)
    {
        if (document.TargetsPdfA && !SettleFont(document, font))
            DropClaim(document);
    }

    /// <summary>The name an embedded standard font has in the file, so that a page is not given it twice.</summary>
    public static string? EmbeddedNameOf(string standardFont) => FaceFor(standardFont)?.Name;

    /// <summary>Takes the PDF/A claim out of the metadata.</summary>
    public static void DropClaim(PdfDocument document)
    {
        if (document.Catalog.ResolveStream(document, "Metadata") is not { } stream
            || (stream.IsFiltered && !stream.TryEnsureDecoded()) || XmpDescription.Load(stream.DecodedData) is not { } packet)
        {
            document.Catalog.Remove("Metadata");
        }
        else if (XmpProperties.Remove(packet, XmpProperties.PdfAId))
        {
            var saved = XmpDescription.Save(packet);
            stream.ReplaceEncoding(saved, saved, filter: null);
        }
        document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
    }

    private static bool SettleForm(PdfDocument document, PdfStream form, int colors, int depth)
    {
        if (depth > MaxDepth)
            return false;
        var valid = true;
        if (form.ResolveName(document, "Subtype") == "Image")
            return !IsPart1(document) || form.GetOptional("SMask") == null;

        if (form.ResolveDictionary(document, "Resources") is not { } resources)
            form["Resources"] = resources = new PdfDictionary();
        foreach (var font in Entries(document, resources, "Font").OfType<PdfDictionary>())
            valid &= SettleFont(document, font);
        foreach (var inner in Entries(document, resources, "XObject").OfType<PdfStream>())
            valid &= SettleForm(document, inner, colors, depth + 1);
        if (IsPart1(document))
            valid &= !Entries(document, resources, "ExtGState").OfType<PdfDictionary>().Any(s => IsTransparent(document, s));
        if (colors != 3)
            DefineRgb(document, resources);
        return valid;
    }

    private static List<PdfObject> Entries(PdfDocument document, PdfDictionary resources, string category) =>
        resources.ResolveDictionary(document, category) is { } entries
            ? [.. entries.Values.Select(document.Resolve)] : [];

    private static bool IsPart1(PdfDocument document) =>
        PdfAIdentityXmp.ReadDeclaredPart(document.GetXmpMetadata() is { } xmp ? Encoding.UTF8.GetString(xmp) : null) == "1";

    private static bool IsOne(PdfDocument document, PdfObject? value) =>
        value == null || (document.Resolve(value).TryGetNumber(out var number) && number == 1);

    private static bool IsTransparent(PdfDocument document, PdfDictionary state) =>
        !IsOne(document, state.GetOptional("ca")) || !IsOne(document, state.GetOptional("CA"))
        || state.ResolveName(document, "BM") is not (null or "Normal" or "Compatible") || state.ResolveName(document, "SMask") is not (null or "None");

    /// <summary>
    /// How many components the file's output intent has. A file without one gets sRGB: nothing in it can have
    /// needed one, so nothing in it changes, and it also serves for blending.
    /// </summary>
    private static int Colors(PdfDocument document)
    {
        if (PdfAOutputIntent.ColorCount(document) is { } count)
            return count;
        document.Catalog.Remove("OutputIntents");
        PdfAOutputIntent.Write(document);
        return 3;
    }

    /// <summary>Under an output intent for print, plain RGB is allowed only where the resources say what it means.</summary>
    private static void DefineRgb(PdfDocument document, PdfDictionary resources)
    {
        if (resources.ResolveDictionary(document, "ColorSpace") is not { } spaces)
            resources["ColorSpace"] = spaces = new PdfDictionary();
        if (!spaces.ContainsKey("DefaultRGB"))
            spaces["DefaultRGB"] = new PdfArray { (PdfObject)new PdfName("ICCBased"), (PdfObject)PdfAOutputIntent.AddSrgbProfile(document) };
    }

    private static bool SettleFont(PdfDocument document, PdfDictionary font)
    {
        if (font.ResolveName(document, "Subtype") != "Type1" || font.ContainsKey("FontDescriptor") || font.ResolveName(document, "BaseFont") is not { } name)
            return true;
        if (font.ResolveName(document, "Encoding") != "WinAnsiEncoding" || FaceFor(name) is not { } face)
            return false;

        // One copy of the program in the file, however many text boxes use it.
        if (!document.TryGetEmbeddedFontObject(face, out var descriptor) || document.Resolve(descriptor) is not PdfDictionary)
        {
            var program = PdfStream.CreateCompressed(face.Program);
            program.SetInt("Length1", face.Program.Length);
            var dictionary = new PdfDictionary();
            foreach (var key in face.Descriptor.Keys)
                dictionary[key] = face.Descriptor[key];
            dictionary["FontFile2"] = document.AddIndirectObject(program);
            descriptor = document.AddIndirectObject(dictionary);
            document.RememberEmbeddedFontObject(face, descriptor);
        }
        font.SetName("Subtype", "TrueType");
        font.SetName("BaseFont", face.Name);
        font.SetInt("FirstChar", 32);
        font.SetInt("LastChar", 255);
        font["Widths"] = new PdfArray(face.Widths.ToArray());
        font["FontDescriptor"] = descriptor;
        return true;
    }

    private static Face? FaceFor(string standardFont) => Faces.GetOrAdd(standardFont, static name =>
    {
        var file = name switch
        {
            "Helvetica" => "LiberationSans-Regular",
            "Helvetica-Bold" => "LiberationSans-Bold",
            "Helvetica-Oblique" => "LiberationSans-Italic",
            "Helvetica-BoldOblique" => "LiberationSans-BoldItalic",
            "Times-Roman" => "LiberationSerif-Regular",
            "Times-Bold" => "LiberationSerif-Bold",
            "Times-Italic" => "LiberationSerif-Italic",
            "Times-BoldItalic" => "LiberationSerif-BoldItalic",
            "Courier" => "LiberationMono-Regular",
            "Courier-Bold" => "LiberationMono-Bold",
            "Courier-Oblique" => "LiberationMono-Italic",
            "Courier-BoldOblique" => "LiberationMono-BoldItalic",
            _ => null, // Symbol and ZapfDingbats: Excise has no font for them.
        };
        using var resource = file == null ? null
            : typeof(Excise.Core.Fonts.AdobeGlyphList).Assembly.GetManifestResourceStream($"StandardFonts/{file}.ttf");
        if (resource == null)
            return null;
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        var font = TrueTypeFontFile.Parse(buffer.ToArray());

        int Scale(int units) => (int)Math.Round(units * 1000.0 / font.UnitsPerEm);
        var glyphs = Enumerable.Range(32, 224)
            .Select(code => WinAnsiEncoding.Decode(code) is var text && text > 0 ? font.GidForCodepoint(text) : 0).ToList();
        var descriptor = new PdfDictionary();
        // The six letters say that the program is a part of the font: the characters a standard font can show.
        var subsetName = "EXCISE+" + font.PostScriptName;
        descriptor.SetName("Type", "FontDescriptor");
        descriptor.SetName("FontName", subsetName);
        descriptor.SetInt("Flags", 32 | (name[0] == 'C' ? 1 : 0) | (name[0] == 'T' ? 2 : 0) | (font.IsItalic ? 64 : 0));
        descriptor["FontBBox"] = PdfArray.FromRectangle(Scale(font.XMin), Scale(font.YMin), Scale(font.XMax), Scale(font.YMax));
        descriptor.SetInt("ItalicAngle", font.IsItalic ? -12 : 0);
        descriptor.SetInt("Ascent", Scale(font.Ascent));
        descriptor.SetInt("Descent", Scale(font.Descent));
        descriptor.SetInt("CapHeight", 729);
        descriptor.SetInt("StemV", font.IsBold ? 140 : 80);
        return new Face(subsetName, TrueTypeSubsetter.Subset(font.Data, glyphs.ToHashSet(), keepCharacterMap: true),
            new PdfArray(glyphs.Select(g => (PdfObject)new PdfInteger(Scale(font.AdvanceWidth(g)))).ToArray()), descriptor);
    });
}
