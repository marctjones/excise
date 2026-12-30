using System.Globalization;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Encryption;
using Excise.Core.Xfa;

namespace Excise.Cli.Commands;

internal static class FormMutationHandler
{
    internal static FillFormResult Fill(
        FillFormRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidatePaths(request.InputPath, request.OutputPath);
        var addInstances = request.AddInstances ?? Array.Empty<string>();
        var removeInstances = request.RemoveInstances ?? Array.Empty<string>();
        if (request.Fields.Count == 0 && addInstances.Count == 0 && removeInstances.Count == 0)
            throw new ArgumentException("At least one field assignment or instance change is required.");
        cancellationToken.ThrowIfCancellationRequested();

        var input = RequireInput(request.InputPath);
        var outputPath = Path.GetFullPath(request.OutputPath);
        using var document = PdfDocumentLifetime.OpenInputForOutput(input.FullName, outputPath, request.Password);
        DocumentPermissionGuard.Require(
            document,
            DocumentAction.FillForms,
            "filling form fields",
            request.IgnorePermissions);

        // #2029: a dynamic XFA form (catalog /NeedsRendering true) is laid out as opening it in the GUI
        // does, its scripts included, so its fields exist to be filled; each value
        // set then writes the form's datasets and lays it out again. Any other document: one catalog read.
        var layoutNotes = new List<string>();
        var layout = Excise.Core.Xfa.PdfXfaLayout.ApplyXfaLayout(document, cancellationToken: cancellationToken);
        if (layout.Status == Excise.Core.Xfa.XfaLayoutStatus.Failed)
            throw new InvalidOperationException($"The dynamic XFA form could not be laid out, so it cannot be filled: {layout.FailureReason}");
        if (layout.Status == Excise.Core.Xfa.XfaLayoutStatus.LaidOut)
            layoutNotes.AddRange(layout.Omissions.Select(o => $"XFA layout: {o}"));

        if (document.GetAcroForm() == null)
            throw new InvalidOperationException("Document has no /AcroForm — nothing to fill.");

        // #2032: repeating subforms of a dynamic XFA form, before the values so that a value can name an
        // added instance. Removals first, all at once: their indices name the instances the form has on open.
        cancellationToken.ThrowIfCancellationRequested();
        Excise.Core.Xfa.XfaDynamicFill.RemoveInstances(document, removeInstances);
        cancellationToken.ThrowIfCancellationRequested();
        Excise.Core.Xfa.XfaDynamicFill.AddInstances(document, addInstances);

        var updated = 0;
        var formNotes = new List<string>();
        var checkNotes = new List<string>();
        foreach (var raw in request.Fields)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var separator = raw.IndexOf('=');
            if (separator <= 0)
            {
                throw new InvalidOperationException(
                    $"Malformed --field '{raw}'. Expected 'FullName=Value'.");
            }

            var name = raw[..separator];
            var value = raw[(separator + 1)..];
            // Read the fields afresh for every assignment: filling an XFA field lays the form out again,
            // which replaces its generated fields. A dynamic XFA field may also be named by a SOM
            // expression (indices optional, "xfa.form." in front, #2029).
            var form = document.GetAcroForm()
                ?? throw new InvalidOperationException("Document has no /AcroForm — nothing to fill.");
            var field = form.FindField(name)
                ?? (Excise.Core.Xfa.XfaDynamicFill.ResolveSomPath(document, name) is { } somName ? form.FindField(somName) : null)
                ?? throw new KeyNotFoundException($"Field '{name}' not found in document.");
            field.Fill(value);
            // Only the last fill's totals are what the saved form holds (#2369).
            formNotes.Clear();
            formNotes.AddRange(field.CalculationProblems);
            // #2690: a dynamic XFA form's own check of the value, which is kept either way.
            checkNotes.AddRange((document.XfaFillSession?.LastCheckProblems ?? []).Select(p => $"XFA: '{name}': {p}"));
            updated++;
        }

        // #2369: totals and formats only a script would work out; excise runs none.
        var (calculated, otherScripts) = Excise.Core.Forms.FormFieldScripts.FindNotRun(document);
        if (Excise.Core.Forms.FormFieldScripts.DescribeNotRun(calculated, otherScripts) is { } notRun)
            formNotes.Add($"This form uses scripts excise doesn't run. {notRun}");

        if (request.Flatten)
        {
            // #2028: fields excise generated for a dynamic XFA form are stamped from their own appearance first.
            Excise.Core.Xfa.PdfXfaLayout.FlattenGeneratedXfaFields(document, forRedaction: false);
            if (Excise.Core.Signatures.VoidedSignatures.Remove(document, keepsBoxes: false, []) is > 0 and var signatures)
                formNotes.Add($"{signatures} certificate signature(s) removed: they do not match a flattened copy.");
            document.FlattenAcroForm();
        }
        cancellationToken.ThrowIfCancellationRequested();
        SavePreservingEncryption(document, outputPath, request.Password);
        // #2013: fields whose static-XFA datasets value could not be updated.
        // #2024 (decision 12): what the filled save removed of the form's certification.
        // #2029: what filling a dynamic XFA form reported (form packet reset, layout omissions).
        var notes = (document.XfaStaticDataSync?.Notes ?? (IEnumerable<string>)Array.Empty<string>())
            .Concat(layoutNotes)
            .Concat(document.XfaFillSession?.Notes.Select(n => n.StartsWith("XFA", StringComparison.Ordinal) ? n : $"XFA layout: {n}")
                ?? Enumerable.Empty<string>())
            // #2689: as the form is after the last fill; an earlier one may have left a formula without its values.
            .Concat((document.XfaFillSession?.CalculationProblems ?? [])
                .Select(p => p.StartsWith(Excise.Core.Xfa.XfaReport.LimitNote, StringComparison.Ordinal) ? $"XFA: {p}" : $"XFA: a script of the form failed: {p}"))
            // #2754: what the form's scripts tell the person who fills it.
            .Concat(layout.ScriptMessages.Concat(document.XfaFillSession?.TakeNewMessages() ?? []).Select(m => $"The form says: {m}"))
            .Concat(checkNotes)
            .Concat(formNotes)
            .Distinct()
            .Concat(Excise.Core.Signatures.CertificationStripper.Describe(document.CertificationRemovals))
            .ToArray();
        return new FillFormResult(input.FullName, outputPath, updated, request.Flatten, notes);
    }

    internal static AddFieldResult AddField(
        AddFieldRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidatePaths(request.InputPath, request.OutputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Type);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Name);
        RefuseUnusedFieldInput(request);
        var rectangle = ParseRectangle(request.Rectangle);
        cancellationToken.ThrowIfCancellationRequested();

        var input = RequireInput(request.InputPath);
        var outputPath = Path.GetFullPath(request.OutputPath);
        using var document = PdfDocumentLifetime.OpenInputForOutput(input.FullName, outputPath, request.Password);
        DocumentPermissionGuard.Require(
            document,
            DocumentAction.CreateFormField,
            "adding form fields",
            request.IgnorePermissions);

        var notes = new List<string>();
        switch (request.Type.ToLowerInvariant())
        {
            case "text":
                document.AddTextField(request.PageNumber, rectangle, request.Name, defaultValue: request.Value);
                break;
            case "checkbox":
            case "btn":
            case "button":
                document.AddCheckBox(
                    request.PageNumber,
                    rectangle,
                    request.Name,
                    defaultChecked: IsChecked(request.Value));
                break;
            case "choice":
            case "combo":
            case "dropdown":
                if (request.Options.Count == 0)
                    throw new ArgumentException("--option is required at least once for --type Choice.");
                document.AddChoiceField(
                    request.PageNumber,
                    rectangle,
                    request.Name,
                    request.Options,
                    defaultValue: request.Value);
                break;
            case "date":
                // PDF/A forbids the AFDate JavaScript; AddDateField omits it for a
                // PDF/A document, so say the date will not be auto-formatted (#1508).
                if (!document.DateFieldIsAutoFormatted())
                    notes.Add("This document is PDF/A, which forbids JavaScript: the date field was added " +
                              "without the AFDate actions, so the date will not be auto-formatted.");
                document.AddDateField(request.PageNumber, rectangle, request.Name, defaultValue: request.Value);
                break;
            case "signature":
            case "sig":
                document.AddSignatureField(request.PageNumber, rectangle, request.Name);
                break;
            default:
                throw new ArgumentException(
                    $"Unknown field type '{request.Type}'. Use Text, Checkbox, Choice, Date, or Signature.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        SavePreservingEncryption(document, outputPath, request.Password);
        return new AddFieldResult(
            input.FullName,
            outputPath,
            request.Type,
            request.Name,
            request.PageNumber,
            rectangle,
            notes);
    }

    internal static AutodetectFieldsResult Autodetect(
        AutodetectFieldsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.InputPath);
        if (request.Apply && string.IsNullOrWhiteSpace(request.OutputPath))
            throw new ArgumentException("--apply requires an output PDF path.");
        cancellationToken.ThrowIfCancellationRequested();

        var input = RequireInput(request.InputPath);
        var outputPath = request.OutputPath == null ? null : Path.GetFullPath(request.OutputPath);
        using var document = request.Apply
            ? PdfDocumentLifetime.OpenInputForOutput(input.FullName, outputPath!)
            : PdfDocument.Open(input.FullName);
        if (request.Apply)
        {
            DocumentPermissionGuard.Require(
                document,
                DocumentAction.CreateFormField,
                "adding detected form fields (--apply)",
                request.IgnorePermissions);
        }

        var suggestions = PdfFormAutoDetector.Scan(document);
        cancellationToken.ThrowIfCancellationRequested();
        var applied = 0;
        if (request.Apply)
        {
            applied = PdfFormAutoDetector.Apply(document, suggestions);
            SavePreservingEncryption(document, outputPath!);
        }

        return new AutodetectFieldsResult(
            input.FullName,
            outputPath,
            suggestions,
            applied);
    }

    internal static PdfRectangle ParseRectangle(string value)
    {
        var parts = value.Split(
            ',',
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4)
            throw new ArgumentException($"Expected --rect 'left,bottom,right,top'; got '{value}'.");

        var numbers = new double[4];
        for (var index = 0; index < numbers.Length; index++)
        {
            if (!double.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[index]))
                throw new ArgumentException($"Bad number in --rect: '{parts[index]}'.");
        }

        return new PdfRectangle(numbers[0], numbers[1], numbers[2], numbers[3]);
    }

    private static void SavePreservingEncryption(PdfDocument document, string outputPath, string? password = null)
        => document.Save(outputPath, document.GetReEncryptionOptions(password));

    /// <summary>
    /// Refuse a value or options that the field type doesn't use, and a checkbox value that is neither on nor
    /// off, before the document is opened.
    /// </summary>
    private static void RefuseUnusedFieldInput(AddFieldRequest request)
    {
        var type = request.Type.ToLowerInvariant();
        if (request.Options.Count > 0 && type is not ("choice" or "combo" or "dropdown"))
            throw new ArgumentException($"--option is only for --type Choice, not {request.Type}.");
        if (type is "signature" or "sig" && request.Value != null)
            throw new ArgumentException("--value is not for --type Signature: a signature field starts empty.");
        if (type is "checkbox" or "btn" or "button" && request.Value != null && !IsChecked(request.Value)
            && !string.Equals(request.Value, "Off", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"--value for a checkbox is Yes or Off, not '{request.Value}'.");
    }

    private static bool IsChecked(string? value) => string.Equals(value, "Yes", StringComparison.OrdinalIgnoreCase);

    private static void ValidatePaths(string inputPath, string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
    }

    private static FileInfo RequireInput(string inputPath)
    {
        var input = new FileInfo(inputPath);
        if (!input.Exists)
            throw new FileNotFoundException("The PDF input file does not exist.", input.FullName);
        return input;
    }
}

internal readonly record struct FillFormRequest(
    string InputPath,
    string OutputPath,
    IReadOnlyList<string> Fields,
    bool Flatten,
    bool IgnorePermissions,
    IReadOnlyList<string>? AddInstances = null,
    IReadOnlyList<string>? RemoveInstances = null,
    string? Password = null);

internal sealed record FillFormResult(
    string InputPath,
    string OutputPath,
    int UpdatedFieldCount,
    bool Flattened,
    IReadOnlyList<string> Notes);

internal readonly record struct AddFieldRequest(
    string InputPath,
    string OutputPath,
    string Type,
    string Name,
    int PageNumber,
    string Rectangle,
    string? Value,
    IReadOnlyList<string> Options,
    bool IgnorePermissions,
    string? Password = null);

internal sealed record AddFieldResult(
    string InputPath,
    string OutputPath,
    string FieldType,
    string FieldName,
    int PageNumber,
    PdfRectangle Rectangle,
    IReadOnlyList<string> Notes);

internal readonly record struct AutodetectFieldsRequest(
    string InputPath,
    string? OutputPath,
    bool Apply,
    bool IgnorePermissions);

internal sealed record AutodetectFieldsResult(
    string InputPath,
    string? OutputPath,
    IReadOnlyList<SuggestedField> Suggestions,
    int AppliedFieldCount);
