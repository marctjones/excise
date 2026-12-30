using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Excise.Core.Localization;
using Excise.Objects.Localization;
using Excise.Objects.Primitives;

namespace Excise.Core.Document.Signing;

/// <summary>The later changes a certification leaves (ISO 32000-2 Table 257). Evidence for checking it is always allowed.</summary>
internal enum ChangeLimit
{
    None,
    NoChanges,
    FillingAndSigning,
}

/// <summary>
/// What the signatures already in a file allow after them (#2560, #2593): whether it may be signed
/// again, in which fields, and which fields may still be filled in.
/// </summary>
/// <remarks>
/// A signature limits later changes in two ways (ISO 32000-2 §12.8.2): DocMDP for the whole file, and
/// FieldMDP for named fields, which a signed field's own <c>/Lock</c> (Table 235) repeats. This reads
/// both and applies the strictest; a change they forbid breaks the signature in other readers even
/// when it is added to the end of the file.
/// </remarks>
internal sealed class SigningRules
{
    /// <summary>DocMDP <c>/P</c> (Table 257): nothing may change.</summary>
    private const int NoChanges = 1;

    /// <summary>Filling in, signing, and comments.</summary>
    private const int CommentsToo = 3;

    private readonly List<FieldLock> _locks = [];
    private readonly HashSet<string> _fieldNames = new(StringComparer.Ordinal);
    private int? _permission;
    private string? _permissionBy;

    private SigningRules(PdfDocument document) => Read(document);

    internal static SigningRules For(PdfDocument document) => new(document);

    /// <summary>Who signed, in the order of the form's fields. "Someone" for a signature that does not say.</summary>
    internal IReadOnlyList<string> Signers { get; private set; } = [];

    /// <summary>Empty signature fields that may be signed.</summary>
    internal IReadOnlyList<string> EmptyFields { get; private set; } = [];

    /// <summary>The name for a new signature field, or null when none may be added.</summary>
    internal string? NewFieldName { get; private set; }

    /// <summary>Why nobody can sign this file any more, or null when somebody can.</summary>
    internal string? Refusal
    {
        get
        {
            if (_permission == NoChanges)
                return MessageText.Format(Messages.LockedThisFileWhenSigningNobody, Start(_permissionBy));
            if (EmptyFields.Count > 0 || NewFieldName != null)
                return null;
            var by = _permission != null ? _permissionBy : _locks.Find(l => l.LocksNewFields)?.By;
            return MessageText.Format(Messages.ThisFileHasNoEmptySignature, Middle(by));
        }
    }

    /// <summary>Why this field cannot be signed, or null when it can. A field that does not exist would be a new one.</summary>
    internal string? RefusalToSign(string fieldName)
    {
        if (Refusal is { } refusal)
            return refusal;
        if (LockOn(fieldName) is { } fieldLock)
            return MessageText.Format(Messages.LockedThisSignatureFieldWhenSigning, Start(fieldLock.By));
        return _permission != null && !_fieldNames.Contains(fieldName)
            ? MessageText.Format(Messages.AllowedNoNewSignatureFieldsSign, Start(_permissionBy))
            : null;
    }

    /// <summary>Whether a signer said that the form may be filled in; false also when nobody said anything.</summary>
    internal bool SaysFillingIsAllowed => _permission is 2 or 3;

    /// <summary>How far the certification limits later changes (Table 257), and who certified; null for no limit it could break.</summary>
    internal (ChangeLimit Limit, string? By)? Limits => _permission switch
    {
        NoChanges => (ChangeLimit.NoChanges, _permissionBy),
        2 => (ChangeLimit.FillingAndSigning, _permissionBy),
        // 3 allows comments too, and this does not tell those from other additions.
        _ => null,
    };

    /// <summary>
    /// Whether comments may be added, changed and removed: not after a certification that allows only filling in and
    /// signing, or nothing (Table 257). A lock on fields says nothing about comments.
    /// </summary>
    internal bool AllowsComments => _permission is null or CommentsToo;

    /// <summary>Whether a signer said how far the file may change, which leaves out all that is not named.</summary>
    internal bool IsLimited => _permission != null;

    /// <summary>Why a form field cannot be filled in without breaking a signature, or null when it can.</summary>
    internal string? RefusalToFill(string fieldName)
    {
        if (_permission == NoChanges)
            return MessageText.Format(Messages.LockedThisFileWhenSigning, Start(_permissionBy));
        return LockOn(fieldName) is { } fieldLock
            ? MessageText.Format(Messages.LockedThisFieldWhenSigning, Start(fieldLock.By))
            : null;
    }

    private FieldLock? LockOn(string fieldName) => _locks.Find(l => l.Covers(fieldName));

    private void Read(PdfDocument document)
    {
        var signers = new List<string>();
        var empty = new List<string>();
        foreach (var (field, name, _) in FieldTree.Walk(document))
        {
            _fieldNames.Add(name);
            if (!SignedFieldDetector.IsSignatureField(document, field) || field.GetOptional("T") == null)
                continue;
            if (field.ResolveDictionary(document, "V") is not { } signature)
            {
                empty.Add(name);
                continue;
            }

            var signer = SignerName.Of(document, signature);
            signers.Add(Start(signer));
            ReadReferences(document, signature, signer);
            if (Dictionary(document, field, "Lock") is { } fieldLock)
            {
                AddLock(document, fieldLock, signer);
                if (Number(document, fieldLock, "P") is { } permission)
                    Limit(permission, signer);
            }
        }

        // The certification signature is normally a field's value too; a file may name it only here.
        if (Dictionary(document, document.Catalog, "Perms") is { } perms && Dictionary(document, perms, "DocMDP") is { } certification)
            ReadReferences(document, certification, SignerName.Of(document, certification));

        Signers = signers;
        EmptyFields = _permission == NoChanges ? [] : empty.Where(name => LockOn(name) == null).ToList();
        if (_permission == null && !_locks.Exists(l => l.LocksNewFields))
        {
            NewFieldName = Enumerable.Range(1, int.MaxValue)
                .Select(i => string.Create(CultureInfo.InvariantCulture, $"Signature{i}"))
                .First(name => !_fieldNames.Contains(name) && LockOn(name) == null);
        }
    }

    private void ReadReferences(PdfDocument document, PdfDictionary signature, string? signer)
    {
        if (signature.ResolveArray(document, "Reference") is not { } references)
            return;
        foreach (var reference in references.Select(document.Resolve).OfType<PdfDictionary>())
        {
            var parameters = Dictionary(document, reference, "TransformParams");
            switch (reference.ResolveName(document, "TransformMethod"))
            {
                case "DocMDP":
                    // Table 257: 2 when it does not say.
                    Limit((parameters != null ? Number(document, parameters, "P") : null) ?? 2, signer);
                    break;
                case "FieldMDP" when parameters != null:
                    AddLock(document, parameters, signer);
                    break;
            }
        }
    }

    private void Limit(int permission, string? signer)
    {
        if (permission is < 1 or > 3 || permission >= _permission)
            return;
        _permission = permission;
        _permissionBy = signer;
    }

    private void AddLock(PdfDocument document, PdfDictionary parameters, string? signer)
    {
        if (ReadLock(document, parameters, signer) is { } fieldLock)
            _locks.Add(fieldLock);
    }

    /// <summary>A field lock dictionary (Table 236) and FieldMDP's parameters (Table 258) have the same two keys.</summary>
    private static FieldLock? ReadLock(PdfDocument document, PdfDictionary parameters, string? signer)
    {
        if (parameters.ResolveName(document, "Action") is not { } action || action is not ("All" or "Include" or "Exclude"))
            return null;
        var names = parameters.ResolveArray(document, "Fields") is { } fields
            ? fields.Select(document.Resolve).OfType<PdfString>().Select(s => s.Value).ToList()
            : [];
        return new FieldLock(action, names, signer);
    }

    /// <summary>
    /// The fields that signing <paramref name="signatureField"/> locks and that no earlier signature
    /// locked already. An earlier signature's fields are left as they are, or it would break.
    /// </summary>
    internal static IReadOnlyList<PdfDictionary> FieldsLockedBySigning(PdfDocument document, PdfDictionary signatureField)
    {
        if (Dictionary(document, signatureField, "Lock") is not { } parameters || ReadLock(document, parameters, null) is not { } fieldLock)
            return [];
        var earlier = For(document);
        return FieldTree.Walk(document)
            .Where(f => !ReferenceEquals(f.Field, signatureField) && f.Field.ContainsKey("T")
                && !(SignedFieldDetector.IsSignatureField(document, f.Field) && f.Field.ContainsKey("V"))
                && fieldLock.Covers(f.FullName) && earlier.RefusalToFill(f.FullName) == null)
            .Select(f => f.Field)
            .ToList();
    }

    private static PdfDictionary? Dictionary(PdfDocument document, PdfDictionary owner, string key) =>
        owner.ResolveDictionary(document, key);

    private static int? Number(PdfDocument document, PdfDictionary owner, string key) =>
        document.Resolve(owner.GetOptional(key) ?? PdfNull.Instance) is PdfInteger number ? (int)number.Value : null;

    private static string Start(string? signer) => signer ?? Messages.Someone;

    private static string Middle(string? signer) => signer ?? Messages.TheSigner;

    private sealed record FieldLock(string Action, IReadOnlyList<string> Names, string? By)
    {
        internal bool LocksNewFields => Action is "All" or "Exclude";

        internal bool Covers(string field) => Action switch
        {
            "All" => true,
            "Include" => IsNamed(field),
            _ => !IsNamed(field),
        };

        /// <summary>Naming a field names the ones below it too.</summary>
        private bool IsNamed(string field) => Names.Any(name =>
            field == name || field.StartsWith(name + ".", StringComparison.Ordinal));
    }
}
