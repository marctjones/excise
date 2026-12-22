using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.IO;
using Excise.Core.Primitives;
using Excise.Core.Writing;

namespace Excise.Core.Signatures;

/// <summary>
/// The answers in a form, to add to the signed file they were typed over (#2593). Filling in fields is
/// a change most signatures allow, but only when it is added to the end of the file.
/// </summary>
/// <remarks>
/// The document on screen may hold other changes, so nothing of it is written: the changed answers
/// are put into the file as it is on disk, which draws them again. Totals are answers like any other.
/// </remarks>
internal sealed class FormAnswers
{
    private readonly List<(string Name, string? Value)> _answers;

    private FormAnswers(List<(string, string?)> answers) => _answers = answers;

    /// <summary>The answers as they are now; later edits do not change them.</summary>
    internal static FormAnswers Of(PdfDocument document) =>
        new(Fields(document).Select(f => (f.FullName, f.Value)).ToList());

    /// <summary>
    /// Why adding these answers to <paramref name="onDisk"/> would break a signature or cannot be done,
    /// or null when it keeps every signature valid.
    /// </summary>
    internal string? RefusalToAddTo(PdfDocument onDisk)
    {
        if (onDisk.IsEncrypted || onDisk.WasRepairedToOpen)
            return "Excise can't add to this file without rewriting it.";
        // An XFA form keeps a second copy of its answers in one part of the file, which holds the whole form.
        if (onDisk.Resolve(onDisk.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance) is PdfDictionary form && form.ContainsKey("XFA"))
            return "Excise can't add answers to an XFA form without rewriting it.";
        if (Changed(onDisk) is not { } changed)
            return "The form's fields are not the ones that were signed.";

        var rules = SigningRules.For(onDisk);
        return changed.Select(c => rules.RefusalToFill(c.Field.FullName)).FirstOrDefault(refusal => refusal != null);
    }

    /// <summary>
    /// Write the file at <paramref name="signedPath"/> with these answers added to
    /// <paramref name="outputPath"/>, which may be the same file. Without a changed answer it is a copy.
    /// </summary>
    /// <param name="expected">The signed file as it was when it was opened: a file changed since is not written over (#1683).</param>
    internal void Save(string signedPath, string outputPath, OnDiskFileState? expected)
    {
        expected?.ThrowIfChangedOnDisk();
        using var update = PdfIncrementalUpdate.Open(
            new FileStream(signedPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
        var isChanged = AddTo(update);
        AtomicFileReplace.Write(outputPath, file =>
        {
            if (isChanged)
            {
                update.WriteTo(file);
                return;
            }
            using var original = new FileStream(signedPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            original.CopyTo(file);
        }, expected: expected);
    }

    /// <summary>Put the changed answers into <paramref name="update"/>'s document. False when none changed.</summary>
    internal bool AddTo(PdfIncrementalUpdate update)
    {
        var document = update.Document;
        if (RefusalToAddTo(document) is { } refusal)
            throw new InvalidOperationException(refusal);
        var changed = Changed(document)!;
        if (changed.Count == 0)
            return false;

        var form = (PdfDictionary)document.Resolve(document.Catalog["AcroForm"]);
        var neededAppearances = form.GetBool("NeedAppearances", false);
        foreach (var (field, value) in changed)
        {
            field.RestoreValue(value);
            update.Include(field.RawDictionary);
            foreach (var widget in field.WidgetDictionaries)
                update.Include(widget);
        }
        if (form.GetBool("NeedAppearances", false) != neededAppearances)
        {
            var hasOwnObject = document.FindObjectNumber(form) != null;
            if (!hasOwnObject)
                document.Catalog["AcroForm"] = form;   // marks the catalog modified
            update.Include(hasOwnObject ? form : document.Catalog);
        }
        return true;
    }

    /// <summary>The fields of <paramref name="onDisk"/> with another answer here; null when the fields themselves differ.</summary>
    private List<(PdfField Field, string? Value)>? Changed(PdfDocument onDisk)
    {
        // By position: a form may have several fields of one name (#1865).
        var fields = Fields(onDisk);
        if (!fields.Select(f => f.FullName).SequenceEqual(_answers.Select(a => a.Name), StringComparer.Ordinal))
            return null;
        return fields.Zip(_answers, (field, answer) => (field, answer.Value))
            .Where(pair => !string.Equals(pair.field.Value, pair.Value, StringComparison.Ordinal))
            .ToList();
    }

    private static List<PdfField> Fields(PdfDocument document) =>
        document.GetAcroForm()?.Fields.Where(f => f.FieldType != PdfFieldType.Signature).ToList() ?? [];
}
