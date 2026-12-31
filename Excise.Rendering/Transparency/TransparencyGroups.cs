using Excise.Core.Document;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;

namespace Excise.Rendering.Transparency;

/// <summary>What a /Group dictionary (ISO 32000-2 §11.6.6) says.</summary>
internal static class TransparencyGroups
{
    internal static bool IsDeviceCmyk(PdfObject? groupObject, PdfDocument document)
    {
        if (groupObject == null)
            return false;

        if (document.Resolve(groupObject) is not PdfDictionary group)
            return false;

        if (!string.Equals(group.ResolveName(document, "S"), "Transparency", StringComparison.Ordinal))
            return false;

        var colorSpaceObject = group.GetOptional("CS");
        if (colorSpaceObject == null)
            return false;

        var resolvedColorSpace = document.Resolve(colorSpaceObject);
        if (resolvedColorSpace is PdfName name)
            return string.Equals(name.Value, "DeviceCMYK", StringComparison.Ordinal);

        try
        {
            var colorSpace = PdfColorSpace.Parse(colorSpaceObject, document);
            return colorSpace.Type == PdfColorSpaceType.DeviceCMYK;
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            return false;
        }
    }
}
