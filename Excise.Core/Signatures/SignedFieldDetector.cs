using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Signatures;

/// <summary>
/// Cheap in-memory check for "does this document have a signed /Sig field" --
/// shared by <see cref="SignatureApplicationService"/>'s already-signed guard
/// (issue #623) and <see cref="PdfDocumentService.HasSignatures"/> (#1415).
/// This is not cryptographic verification -- <see cref="SignatureVerificationService"/>
/// does that, from a saved file path. This only asks whether editing risks
/// invalidating something, so it stays a plain AcroForm field-tree walk.
/// </summary>
internal static class SignedFieldDetector
{
    public static bool HasSignedField(PdfDocument document)
        => FieldTree.Walk(document).Any(f => IsSignatureField(document, f.Field) && f.Field.GetOptional("V") != null);

    internal static bool IsSignatureField(PdfDocument document, PdfDictionary field) =>
        FieldTree.TypeOf(document.Resolve, field) == "Sig";
}
