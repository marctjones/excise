using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Interchange;

/// <summary>Takes the form values or the comments out of a PDF, to be written as FDF or XFDF. The PDF is not changed.</summary>
internal static class FormsDataExport
{
    private const int PasswordFlag = 0x2000;

    /// <summary>The values of the form's fields, blank ones too, so that importing them blanks the others.</summary>
    /// <param name="pdfPath">Only the file's name goes into the data file, not the folder.</param>
    internal static FormsDataFile FormValues(PdfDocument document, string pdfPath)
    {
        var file = NewFile(document, pdfPath);
        var passwords = 0;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in document.GetAcroForm()?.Fields ?? [])
        {
            if (field.FullName.Length == 0 || field.IsPushButton
                || field.FieldType is PdfFieldType.Signature or PdfFieldType.Unknown || !names.Add(field.FullName))
                continue;
            // §12.7.5.3 Table 231: a password is never stored in a file.
            if (field.FieldType == PdfFieldType.Text && (field.Flags & PasswordFlag) != 0)
            {
                passwords++;
                continue;
            }
            var isButton = field.FieldType == PdfFieldType.Button;
            var several = field.Value == null && field.RawDictionary.GetOptional("V") is { } v && document.Resolve(v) is PdfArray array
                ? array.Select(document.Resolve).OfType<PdfString>().Select(s => s.Value).ToList()
                : null;
            file.AddField(new FormsDataField(
                field.FullName, several ?? (field.Value is { } value ? [value] : isButton ? ["Off"] : []), isButton));
        }
        if (passwords > 0)
            file.AddNote(passwords == 1 ? "A password field was left out." : $"{passwords} password fields were left out.");
        return file;
    }

    /// <summary>The comments on every page, with their replies and review states.</summary>
    /// <param name="pdfPath">Only the file's name goes into the data file, not the folder.</param>
    internal static FormsDataFile Comments(PdfDocument document, string pdfPath)
    {
        var file = NewFile(document, pdfPath);
        var cloner = new PdfObjectCloner(file.Objects);
        var cloned = new Dictionary<(int, int), PdfReference>();
        var (hidden, attached, signatures) = (0, 0, 0);
        for (var number = 1; number <= document.PageCount; number++)
        {
            var going = new List<PdfAnnotation>();
            foreach (var (_, annotation) in document.GetPage(number).GetReviewAnnotations())
            {
                const PdfAnnotationFlags notShown = PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView;
                if (annotation.Subtype == PdfAnnotationSubtype.Redact)
                    continue;
                if (annotation.Subtype == PdfAnnotationSubtype.FileAttachment)
                    attached++;
                else if (PdfSignaturePictures.IsSignaturePicture(annotation))
                    signatures++;
                else if ((annotation.Flags & notShown) != 0 && !PdfCommentInventory.IsStateCarrier(annotation))
                    hidden++;
                else
                    going.Add(annotation);
            }

            var names = new Dictionary<PdfDictionary, string>(ReferenceEqualityComparer.Instance);
            foreach (var annotation in going)
                names.TryAdd(annotation.RawDictionary, CommentNames.Of(annotation, number));
            foreach (var annotation in going)
            {
                string? answered = null;
                if (annotation.RawDictionary.GetOptional("IRT") is { } irt
                    && (document.Resolve(irt) is not PdfDictionary parent || !names.TryGetValue(parent, out answered))
                    && PdfCommentInventory.IsStateCarrier(annotation))
                    continue; // the state of a comment that stays behind
                file.AddAnnotation(new FormsDataAnnotation(
                    number - 1, Copy(document, annotation, names[annotation.RawDictionary], answered, cloner, cloned))
                {
                    Card = annotation.Subtype == PdfAnnotationSubtype.Text ? annotation.PopupRect?.Normalize() : null,
                });
            }
        }

        if (hidden > 0)
            file.AddNote(hidden == 1 ? "A hidden comment was left out." : $"{hidden} hidden comments were left out.");
        if (attached > 0)
            file.AddNote(attached == 1 ? "A file attached to a page was left out." : $"{attached} files attached to pages were left out.");
        if (signatures > 0)
            file.AddNote(signatures == 1 ? "A signature picture was left out." : $"{signatures} signature pictures were left out.");
        return file;
    }

    private static PdfDictionary Copy(
        PdfDocument document, PdfAnnotation annotation, string name, string? answered,
        PdfObjectCloner cloner, Dictionary<(int, int), PdfReference> cloned)
    {
        var from = annotation.RawDictionary;
        var copy = new PdfDictionary();
        foreach (var key in PdfAnnotationTransfer.Kept.Append("QuadPoints").Append("M"))
            if (from.GetOptional(key) is { } value && cloner.CloneObject(document, value, cloned) is var kept and not PdfNull)
                copy[key] = kept;
        copy["Type"] = new PdfName("Annot");
        copy["NM"] = PdfString.FromUnicode(name);
        if (answered != null)
            copy["IRT"] = PdfString.FromUnicode(answered);
        else
            copy.Remove("RT");
        if (from.GetOptional("AP") is { } ap && document.Resolve(ap) is PdfDictionary looks && looks.GetOptional("N") is { } normal
            && cloner.CloneObject(document, normal, cloned) is var look and not PdfNull)
        {
            copy["AP"] = new PdfDictionary { ["N"] = look };
            CommentImport.CutTies(look, cloner.Target);
        }
        return copy;
    }

    private static FormsDataFile NewFile(PdfDocument document, string pdfPath) => new()
    {
        PdfName = Path.GetFileName(pdfPath),
        PdfId = FormsDataFile.IdOf(document),
    };
}
