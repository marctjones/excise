using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>The output intent of a PDF/A file: what its plain colors mean.</summary>
internal static class PdfAOutputIntent
{
    /// <summary>How many components the output intent's profile has; null when there is none.</summary>
    internal static int? ColorCount(PdfDocument document)
    {
        if (document.Catalog.ResolveArray(document, "OutputIntents") is not { } intents)
            return null;
        return intents.Select(document.Resolve).OfType<PdfDictionary>()
            .Select(i => document.Resolve(i.GetOptional("DestOutputProfile") ?? PdfNull.Instance)).OfType<PdfStream>()
            .Select(p => (int?)(document.Resolve(p.GetOptional("N") ?? PdfNull.Instance) as PdfInteger)?.Value)
            .FirstOrDefault(n => n != null);
    }

    internal static void Write(PdfDocument document)
    {
        if (document.Catalog.ContainsKey("OutputIntents")) return;

        var iccRef = AddSrgbProfile(document);
        var outputIntent = new PdfDictionary();
        outputIntent.SetName("Type", "OutputIntent");
        outputIntent.SetName("S", "GTS_PDFA1");
        outputIntent.SetString("OutputConditionIdentifier", "sRGB IEC61966-2.1");
        outputIntent.SetString("Info", "sRGB IEC61966-2.1");
        outputIntent.Set("DestOutputProfile", iccRef);

        document.Catalog["OutputIntents"] = new PdfArray(outputIntent);
    }

    internal static PdfReference AddSrgbProfile(PdfDocument document)
    {
        var icc = Convert.FromBase64String(SrgbIccProfileBase64);
        var iccDict = new PdfDictionary();
        iccDict.SetInt("N", 3);
        iccDict.SetInt("Length", icc.Length);
        return document.AddIndirectObject(new PdfStream(iccDict, icc));
    }

    // Minimal valid sRGB v2 ICC profile (736 bytes), suitable for PDF/A OutputIntent embedding.
    private const string SrgbIccProfileBase64 =
        "AAAC4GxjbXMCEAAAbW50clJHQiBYWVogB+IAAwAUAAkADgAdYWNzcE1TRlQAAAAAc2F3c2N0cmwAAAAAAAAAAAAAAAAAAPbWAAEAAAAA0y1oYW5kk7I0qQ6wIoqY/Zqvo2eJmwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAJZGVzYwAAAPAAAABfY3BydAAAAQwAAAAMd3RwdAAAARgAAAAUclhZWgAAASwAAAAUZ1hZWgAAAUAAAAAUYlhZWgAAAVQAAAAUclRSQwAAAWgAAAF4Z1RSQwAAAWgAAAF4YlRSQwAAAWgAAAF4ZGVzYwAAAAAAAAAFc1JHQgAAAAAAAAAAAAAAAHRleHQAAAAAQ0MwAFhZWiAAAAAAAADzVAABAAAAARbJWFlaIAAAAAAAAG+gAAA48gAAA49YWVogAAAAAAAAYpYAALeJAAAY2lhZWiAAAAAAAAAkoAAAD4UAALbEY3VydgAAAAAAAAC2AAAAHAA4AFQAcACMAKgAxADhAQABIgFGAW0BlQHBAfACIAJVAosCxAMBAz8DggPGBA4EWQSnBPkFTAWkBf4GXAa+ByEHigf0CGMI1QlJCcMKPwq/C0ILyQxUDOENdA4JDqIPQA/gEIURLRHaEooTPhP2FLIVcRY2Fv0XyhiZGW4aRhsiHAMc5x3QHr0friCkIZ4inCOfJKUlsSbAJ9Uo7SoKKyssUS18Lqov3jEWMlIzlDTZNiQ3czjGOiA7fDzfPkU/sEEhQpZEEEWPRxJIm0ooS7tNUU7uUI9SNVPgVZBXRVkAWr5chF5MYBth72PHZaZniWlxa19tUW9KcUZzSnVRd155cXuIfaZ/yIHwhB6GUIiJisWNCY9RkZ+T85ZLmKubDp14n+eiW6TWp1ap26xnrvexj7Qqtsy5dLwhvtXBjcRMxxDJ2syrz3/SXNU92CTbEt4E4P7j/OcB6gztHPA081D2c/mb/Mr//w==";
}
