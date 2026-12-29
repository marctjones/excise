using System.CommandLine;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Excise.Cli.Commands;
using Excise.Core.Automation;
using Excise.Core.Document;
using Excise.Core.Parsing;
using Excise.Core.Redaction;

namespace Excise.Cli;

partial class Program
{
    private const int AutomationExitSuccess = 0;
    private const int AutomationExitOperationFailed = 1;
    private const int AutomationExitContractError = 2;

    private static Command CreateBatchCommand()
    {
        var workflowArg = new Argument<FileInfo>("workflow")
        {
            Description = "Automation workflow JSON file",
        };
        var outputOption = new Option<FileInfo?>("--output", "-o")
        {
            Description = "Optional JSON report path",
        };
        var jsonOption = new Option<bool>("--json")
        {
            Description = "Write the final workflow report as JSON to stdout",
            DefaultValueFactory = _ => false,
        };
        var progressOption = new Option<bool>("--progress")
        {
            Description = "Write newline-delimited JSON progress events to stderr",
            DefaultValueFactory = _ => false,
        };

        var command = new Command("batch", "Run a stable JSON automation workflow without screen automation")
        {
            workflowArg,
            outputOption,
            jsonOption,
            progressOption,
        };

        command.SetAction(parseResult => ExecuteBatchCommand(
            parseResult.GetValue(workflowArg)!,
            parseResult.GetValue(outputOption),
            parseResult.GetValue(jsonOption),
            parseResult.GetValue(progressOption)));

        return command;
    }

    private static int ExecuteBatchCommand(FileInfo workflowFile, FileInfo? outputFile, bool json, bool progress)
    {
        if (!workflowFile.Exists)
            return CompleteBatchContractError(json, outputFile, $"Workflow file not found: {workflowFile.FullName}");

        AutomationBatchWorkflow? workflow;
        try
        {
            workflow = JsonSerializer.Deserialize(
                File.ReadAllText(workflowFile.FullName),
                CliJsonContext.Default.AutomationBatchWorkflow);
        }
        catch (JsonException ex)
        {
            return CompleteBatchContractError(json, outputFile, $"Invalid workflow JSON: {ex.Message}");
        }

        if (workflow == null || workflow.Steps is null || workflow.Steps.Length == 0)
            return CompleteBatchContractError(json, outputFile, "Workflow must contain at least one step.");

        // Before the first step runs, so that a misspelled setting never costs a half-finished workflow.
        if (FindUnusableSetting(workflow) is { } unusable)
            return CompleteBatchContractError(json, outputFile, unusable);

        var report = RunAutomationBatch(workflow, workflowFile.DirectoryName ?? Directory.GetCurrentDirectory(), progress);
        if (outputFile != null)
        {
            EnsureOutputParent(outputFile.FullName);
            File.WriteAllText(outputFile.FullName, JsonSerializer.Serialize(report, CliJsonContext.Default.AutomationBatchReport));
        }

        if (json)
        {
            WriteJson(report);
        }
        else
        {
            Console.WriteLine($"Batch {report.OverallStatus}: {report.PassedCount}/{report.Steps.Count} step(s) passed");
            foreach (var step in report.Steps)
            {
                var suffix = step.Error == null ? string.Empty : $" - {step.Error.Code}: {step.Error.Message}";
                Console.WriteLine($"  {step.Status} {step.Id} {step.Command}{suffix}");
            }
        }

        var exitCode = report.OverallStatus == "PASS"
            ? AutomationExitSuccess
            : report.Steps.Any(s => s.Error?.Category is "SCHEMA" or "SECURITY")
                ? AutomationExitContractError
                : AutomationExitOperationFailed;

        return exitCode;
    }

    private static int CompleteBatchContractError(bool json, FileInfo? outputFile, string message)
    {
        var report = new AutomationBatchReport(
            1,
            DateTimeOffset.UtcNow,
            "FAIL",
            0,
            0,
            [
                new AutomationBatchStepReport(
                    "workflow",
                    "workflow.load",
                    "FAIL",
                    0,
                    0,
                    null,
                    new AutomationStepError("INVALID_WORKFLOW", "SCHEMA", message))
            ]);

        if (outputFile != null)
        {
            EnsureOutputParent(outputFile.FullName);
            File.WriteAllText(outputFile.FullName, JsonSerializer.Serialize(report, CliJsonContext.Default.AutomationBatchReport));
        }

        if (json)
            WriteJson(report);
        else
            Console.Error.WriteLine(message);

        return AutomationExitContractError;
    }

    /// <summary>The settings each command reads, besides <c>id</c>, <c>command</c> and <c>input</c>.</summary>
    private static string[]? SettingsOf(string? command) => command switch
    {
        PdfCommandIds.DocumentInfo => ["password"],
        PdfCommandIds.ExtractText => ["password", "page", "ignorePermissions", "forAccessibility"],
        PdfCommandIds.RenderPage => ["output", "password", "page", "dpi", "ignorePermissions"],
        PdfCommandIds.FillForm => ["output", "password", "field", "fields", "flatten", "ignorePermissions"],
        PdfCommandIds.AddFormField =>
            ["output", "password", "type", "name", "page", "rect", "value", "option", "ignorePermissions"],
        PdfCommandIds.ApplyRedaction =>
            ["output", "password", "text", "caseSensitive", "confirmDestructive", "allowDecrypt", "keepAttachments", "profile"],
        PdfCommandIds.AuditHiddenText => ["password", "allowFindings"],
        _ => null,
    };

    /// <summary>
    /// What to say about the first setting that Excise doesn't know or that its step doesn't use, or null.
    /// Names that start with <c>$</c>, such as <c>$schema</c>, are for other programs. An unknown command is
    /// left to its step.
    /// </summary>
    private static string? FindUnusableSetting(AutomationBatchWorkflow workflow)
    {
        static string? Unknown(Dictionary<string, JsonElement>? names) =>
            names?.Keys.FirstOrDefault(name => !name.StartsWith('$'));

        if (Unknown(workflow.OtherNames) is { } unknownInWorkflow)
            return $"Unknown workflow setting '{unknownInWorkflow}'. Use schemaVersion, stopOnError and steps.";

        for (var i = 0; i < workflow.Steps.Length; i++)
        {
            var step = workflow.Steps[i];
            if (step is null)
                return $"Step {i + 1} is empty.";

            var place = string.IsNullOrWhiteSpace(step.Id) ? $"Step {i + 1}" : $"Step {i + 1} ('{step.Id}')";
            var settings = SettingsOf(NormalizeAutomationCommand(step.Command));
            if (Unknown(step.OtherNames) is { } unknown)
            {
                return $"{place}: unknown setting '{unknown}'." +
                       (settings is null ? string.Empty : $" {step.Command} uses input, {string.Join(", ", settings)}.");
            }
            if (settings is not null && step.GivenSettings().FirstOrDefault(name => !settings.Contains(name)) is { } unused)
                return $"{place}: {step.Command} doesn't use '{unused}'. It uses input, {string.Join(", ", settings)}.";
        }

        return null;
    }

    private static AutomationBatchReport RunAutomationBatch(
        AutomationBatchWorkflow workflow,
        string baseDirectory,
        bool progress)
    {
        var reports = new List<AutomationBatchStepReport>();
        var stopOnError = workflow.StopOnError ?? true;
        var total = workflow.Steps.Length;

        for (var i = 0; i < total; i++)
        {
            var step = workflow.Steps[i];
            var id = string.IsNullOrWhiteSpace(step.Id) ? $"step-{i + 1}" : step.Id!;
            var command = NormalizeAutomationCommand(step.Command);
            var stopwatch = Stopwatch.StartNew();

            WriteProgress(progress, new AutomationProgressEvent(
                "step-start", DateTimeOffset.UtcNow, i + 1, total, id, command));

            AutomationBatchStepReport stepReport;
            try
            {
                if (command == null)
                    throw new AutomationContractException(
                        "UNKNOWN_COMMAND",
                        $"Unknown or missing automation command '{step.Command}'.");

                var result = ExecuteAutomationStep(command, step, baseDirectory);
                stopwatch.Stop();
                stepReport = new AutomationBatchStepReport(
                    id,
                    command,
                    "PASS",
                    AutomationExitSuccess,
                    stopwatch.ElapsedMilliseconds,
                    result,
                    null);
            }
            catch (AutomationContractException ex)
            {
                stopwatch.Stop();
                stepReport = new AutomationBatchStepReport(
                    id,
                    command ?? step.Command ?? string.Empty,
                    "FAIL",
                    AutomationExitContractError,
                    stopwatch.ElapsedMilliseconds,
                    null,
                    new AutomationStepError(ex.Code, ex.Category, ex.Message));
            }
#pragma warning disable CA1031 // process boundary: a failed step, out of memory included, is reported FAIL with a non-zero exit (#1679)
            catch (Exception ex)
            {
                stopwatch.Stop();
                var error = CategorizeAutomationException(ex);
                stepReport = new AutomationBatchStepReport(
                    id,
                    command ?? step.Command ?? string.Empty,
                    "FAIL",
                    AutomationExitOperationFailed,
                    stopwatch.ElapsedMilliseconds,
                    null,
                    error);
            }
#pragma warning restore CA1031

            reports.Add(stepReport);

            WriteProgress(progress, new AutomationProgressEvent(
                "step-complete", DateTimeOffset.UtcNow, i + 1, total, id, stepReport.Command,
                stepReport.Status, stepReport.ElapsedMs, stepReport.Error?.Code));

            if (stepReport.Status != "PASS" && stopOnError)
                break;
        }

        var passed = reports.Count(r => r.Status == "PASS");
        return new AutomationBatchReport(
            workflow.SchemaVersion ?? 1,
            DateTimeOffset.UtcNow,
            passed == reports.Count && reports.Count == total ? "PASS" : "FAIL",
            passed,
            reports.Count,
            reports);
    }

    private static JsonElement ExecuteAutomationStep(
        string command,
        AutomationBatchStep step,
        string baseDirectory)
    {
        try
        {
            return ExecuteAutomationStepCore(command, step, baseDirectory);
        }
        catch (PdfPermissionDeniedException ex)
        {
            // #642: document /P permissions denied the step and the step
            // didn't set ignorePermissions: true. Same SECURITY category
            // as the #638 decrypt confirmation.
            var message = ex.Message.Contains("ignorePermissions", StringComparison.Ordinal)
                ? ex.Message
                : ex.Message + " (In batch workflows, the override is ignorePermissions: true on this step.)";
            throw new AutomationContractException("PERMISSION_DENIED", message, "SECURITY");
        }
        catch (DocumentPageOutOfRangeException ex)
        {
            throw new AutomationContractException(
                "PAGE_OUT_OF_RANGE",
                $"Page {ex.PageNumber} is outside the document range 1..{ex.PageCount}.");
        }
        catch (PdfPortfolioRedactionException ex)
        {
            // #1572: refused before anything was written.
            throw new AutomationContractException("PORTFOLIO_REFUSED", ex.Message, "SECURITY");
        }
        catch (AttachmentRedactionRefusedException ex)
        {
            throw new AutomationContractException("ATTACHMENT_REFUSED", ex.Message, "SECURITY");
        }
    }

    private static JsonElement ExecuteAutomationStepCore(
        string command,
        AutomationBatchStep step,
        string baseDirectory)
    {
        // Each step's result has its OWN key order (document.info emits pageCount third,
        // text.extract second), so a single union record cannot reproduce the output. Serialising
        // each typed result to a JsonElement here keeps the shapes distinct AND keeps the report
        // AOT-safe: the declared type at every call is concrete, never `object`.
        var context = CliJsonContext.Default;
        return command switch
        {
            PdfCommandIds.DocumentInfo => Element(ExecuteInfoStep(step, baseDirectory), context.InfoStepResult),
            PdfCommandIds.ExtractText => Element(ExecuteTextStep(step, baseDirectory), context.TextStepResult),
            PdfCommandIds.RenderPage => Element(ExecuteRenderStep(step, baseDirectory), context.RenderStepResult),
            PdfCommandIds.FillForm => Element(ExecuteFillFormStep(step, baseDirectory), context.FillFormStepResult),
            PdfCommandIds.AddFormField => Element(ExecuteAddFieldStep(step, baseDirectory), context.AddFieldStepResult),
            PdfCommandIds.ApplyRedaction => Element(ExecuteRedactionStep(step, baseDirectory), context.RedactionStepResult),
            PdfCommandIds.AuditHiddenText => Element(ExecuteAuditStep(step, baseDirectory), context.AuditStepResult),
            _ => throw new AutomationContractException("UNKNOWN_COMMAND", $"Unsupported automation command '{command}'."),
        };
    }

    private static InfoStepResult ExecuteInfoStep(AutomationBatchStep step, string baseDirectory)
    {
        var input = ResolveRequiredInputPath(step.Input, baseDirectory);
        var result = InfoCommandHandler.Execute(new DocumentInfoRequest(input, step.Password));
        return new InfoStepResult(
            result.FilePath, result.Version, result.PageCount, result.Encrypted, result.Metadata);
    }

    private static TextStepResult ExecuteTextStep(AutomationBatchStep step, string baseDirectory)
    {
        var input = ResolveRequiredInputPath(step.Input, baseDirectory);
        var result = TextInspectionHandler.Execute(new TextInspectionRequest(
            input,
            step.Password,
            step.Page,
            step.IgnorePermissions ?? false,
            step.ForAccessibility ?? false,
            AccessibilityHint: "forAccessibility: true",
            OverrideHint: "ignorePermissions: true on this step"));
        return new TextStepResult(result.FilePath, result.PageCount, result.Pages);
    }

    private static RenderStepResult ExecuteRenderStep(AutomationBatchStep step, string baseDirectory)
    {
        var input = ResolveRequiredInputPath(step.Input, baseDirectory);
        var output = ResolveRequiredOutputPath(step.Output, baseDirectory);
        var page = step.Page ?? 1;
        var dpi = step.Dpi ?? 150;
        var rendered = RenderPageHandler.Execute(new RenderPageRequest(
            input,
            output,
            step.Password,
            page,
            dpi,
            step.IgnorePermissions ?? false,
            OverrideHint: "ignorePermissions: true on this step"));
        return new RenderStepResult(
            rendered.InputPath, rendered.OutputPath,
            rendered.PageNumber, rendered.Dpi, rendered.Width, rendered.Height);
    }

    private static FillFormStepResult ExecuteFillFormStep(AutomationBatchStep step, string baseDirectory)
    {
        var input = ResolveRequiredInputPath(step.Input, baseDirectory);
        var output = ResolveRequiredOutputPath(step.Output, baseDirectory);
        EnsureMutationWritesCopy(input, output);
        var fields = ResolveFieldAssignments(step);
        if (fields.Length == 0)
            throw new AutomationContractException("MISSING_FIELDS", "form.fillForm requires fields or field assignments.");

        EnsureOutputParent(output);
        var result = FormMutationHandler.Fill(new FillFormRequest(
            input,
            output,
            fields,
            step.Flatten ?? false,
            step.IgnorePermissions ?? false,
            Password: step.Password));
        return new FillFormStepResult(
            result.InputPath, result.OutputPath, result.UpdatedFieldCount, result.Flattened);
    }

    private static AddFieldStepResult ExecuteAddFieldStep(AutomationBatchStep step, string baseDirectory)
    {
        var input = ResolveRequiredInputPath(step.Input, baseDirectory);
        var output = ResolveRequiredOutputPath(step.Output, baseDirectory);
        EnsureMutationWritesCopy(input, output);
        if (string.IsNullOrWhiteSpace(step.Name))
            throw new AutomationContractException("MISSING_NAME", "form.addField requires name.");
        if (string.IsNullOrWhiteSpace(step.Rect))
            throw new AutomationContractException("MISSING_RECT", "form.addField requires rect.");

        EnsureOutputParent(output);
        var result = FormMutationHandler.AddField(new AddFieldRequest(
            input,
            output,
            step.Type ?? "Text",
            step.Name!,
            step.Page ?? 1,
            step.Rect!,
            step.Value,
            step.Option ?? Array.Empty<string>(),
            step.IgnorePermissions ?? false,
            Password: step.Password));

        return new AddFieldStepResult(
            result.InputPath, result.OutputPath,
            result.FieldName, result.FieldType, result.PageNumber);
    }

    private static RedactionStepResult ExecuteRedactionStep(AutomationBatchStep step, string baseDirectory)
    {
        if (step.ConfirmDestructive != true)
            throw new AutomationContractException(
                "DESTRUCTIVE_CONFIRMATION_REQUIRED",
                "redaction.apply requires confirmDestructive: true.",
                "SECURITY");

        if (string.IsNullOrEmpty(step.Text))
            throw new AutomationContractException("MISSING_TEXT", "redaction.apply requires non-empty text.");

        var input = ResolveRequiredInputPath(step.Input, baseDirectory);
        var output = ResolveRequiredOutputPath(step.Output, baseDirectory);
        EnsureMutationWritesCopy(input, output);
        EnsureOutputParent(output);

        // #643: encrypted sources re-encrypt by default with the same
        // parameters and the step's password; allowDecrypt: true is now the
        // explicit opt-OUT that writes an unprotected copy (it was the #638
        // opt-in to proceed at all, back when excise could not write /Encrypt).
        var result = RedactCommandHandler.Execute(new RedactCommandRequest(
            input,
            output,
            step.Text!,
            step.CaseSensitive ?? false,
            step.AllowDecrypt ?? false,
            Password: step.Password,
            KeepAttachments: step.KeepAttachments ?? false,   // #1572
            Profile: ParseProfile(step.Profile)));   // #1586
        foreach (var diagnostic in result.Diagnostics)
            Console.Error.WriteLine(diagnostic);
        return new RedactionStepResult(
            input,
            output,
            result.Count,
            step.CaseSensitive ?? false,
            // #916/#905 — carriers the redaction could not examine (bookmark
            // titles, annotations away from the box, terms under the scrub
            // floor). A batch run is unattended, so reporting this in the step
            // result is the only way it reaches anyone.
            result.CarrierNotes,
            // #1572: every attachment removed or kept, by name and size.
            result.Attachments.Select(a => new RedactionAttachmentResult(
                a.Name, a.SizeBytes, a.Location, a.Disposition.ToString(), a.Detail)).ToArray(),
            // #1586: what the output profile removed WHOLE, and whether the
            // output is still accessible. Unattended runs have no other route
            // to a human.
            ParseProfile(step.Profile).ToString(),
            result.Removals.Select(r => r.ToString()).ToArray(),
            result.AccessibilityRemoved);
    }

    /// <summary>
    /// The batch step's <c>profile</c> (#1586). An unrecognised value is a
    /// contract error, never a silent fall back to the weaker profile: a
    /// typo that quietly gave you less redaction than you asked for is the
    /// failure mode this project keeps finding.
    /// </summary>
    private static Excise.Core.Redaction.RedactionProfile ParseProfile(string? name) => name switch
    {
        null or "" or "standard" => Excise.Core.Redaction.RedactionProfile.Standard,
        "maximum" => Excise.Core.Redaction.RedactionProfile.Maximum,
        _ => throw new AutomationContractException(
            "INVALID_PROFILE",
            $"redaction.apply profile '{name}' is not recognised. Use 'standard' or 'maximum'."),
    };

    private static AuditStepResult ExecuteAuditStep(AutomationBatchStep step, string baseDirectory)
    {
        var input = ResolveRequiredInputPath(step.Input, baseDirectory);
        var result = AuditInspectionHandler.Execute(new AuditInspectionRequest(
            input,
            step.Password));
        var hits = result.StructuralHits;
        if (hits.Count > 0 && step.AllowFindings != true)
            throw new AutomationValidationException(
                "HIDDEN_TEXT_FOUND",
                $"Hidden-text audit found {hits.Count} issue(s). Set allowFindings: true to record findings without failing the workflow.");

        return new AuditStepResult(
            result.FilePath,
            hits.Count,
            hits.Select(hit => new AuditStepHit(
                hit.PageNumber,
                hit.Text,
                hit.HiddenBy,
                [hit.BoundingBox.Left, hit.BoundingBox.Bottom,
                 hit.BoundingBox.Right, hit.BoundingBox.Top])).ToArray());
    }

    private static void WriteJson(AutomationBatchReport value)
        => Console.WriteLine(JsonSerializer.Serialize(value, CliJsonContext.Default.AutomationBatchReport));

    private static string? NormalizeAutomationCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;

        return command.Trim() switch
        {
            "info" => PdfCommandIds.DocumentInfo,
            "text" => PdfCommandIds.ExtractText,
            "render" => PdfCommandIds.RenderPage,
            "fill-form" => PdfCommandIds.FillForm,
            "add-field" => PdfCommandIds.AddFormField,
            "redact" => PdfCommandIds.ApplyRedaction,
            "audit" or "audit-hidden-text" => PdfCommandIds.AuditHiddenText,
            var value => value,
        };
    }

    private static string ResolveRequiredInputPath(string? path, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new AutomationContractException("MISSING_INPUT", "Step requires an input PDF path.");

        var resolved = ResolvePath(path, baseDirectory);
        if (!File.Exists(resolved))
            throw new FileNotFoundException($"Input PDF not found: {resolved}", resolved);

        return resolved;
    }

    private static string ResolveRequiredOutputPath(string? path, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new AutomationContractException("MISSING_OUTPUT", "Step requires an output path.");

        return ResolvePath(path, baseDirectory);
    }

    private static string ResolvePath(string path, string baseDirectory)
        => Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(baseDirectory, path));

    private static void EnsureMutationWritesCopy(string input, string output)
    {
        if (string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.Ordinal))
            throw new AutomationContractException(
                "UNSAFE_OVERWRITE_REFUSED",
                "Mutating automation commands must write to a different output path.",
                "SECURITY");
    }

    private static void EnsureOutputParent(string outputPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
    }

    private static string[] ResolveFieldAssignments(AutomationBatchStep step)
    {
        var assignments = new List<string>();
        if (step.Field != null)
            assignments.AddRange(step.Field);

        if (step.Fields != null)
        {
            foreach (var (name, value) in step.Fields)
                assignments.Add($"{name}={value}");
        }

        return assignments.ToArray();
    }

    private static AutomationStepError CategorizeAutomationException(Exception ex)
    {
        if (ex is AutomationValidationException validation)
            return new AutomationStepError(validation.Code, "VALIDATION", validation.Message);
        if (ex is FileNotFoundException)
            return new AutomationStepError("FILE_NOT_FOUND", "INPUT", ex.Message);
        if (ex is PdfEncryptionNotSupportedException)
            return new AutomationStepError("PASSWORD_OR_ENCRYPTION_ERROR", "INPUT", ex.Message);
        if (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
            return new AutomationStepError("INVALID_INPUT", "INPUT", ex.Message);

        return new AutomationStepError("OPERATION_FAILED", "RUNTIME", ex.Message);
    }

    private static void WriteProgress(bool enabled, AutomationProgressEvent progressEvent)
    {
        if (!enabled)
            return;

        Console.Error.WriteLine(JsonSerializer.Serialize(
            progressEvent, CliProgressJsonContext.Default.AutomationProgressEvent));
    }

    private static JsonElement Element<T>(T value, JsonTypeInfo<T> typeInfo)
        => JsonSerializer.SerializeToElement(value, typeInfo);

    private sealed class AutomationContractException(string code, string message, string category = "SCHEMA")
        : Exception(message)
    {
        public string Code { get; } = code;
        public string Category { get; } = category;
    }

    private sealed class AutomationValidationException(string code, string message)
        : Exception(message)
    {
        public string Code { get; } = code;
    }



    internal sealed record AutomationBatchWorkflow(
        int? SchemaVersion,
        bool? StopOnError,
        AutomationBatchStep[] Steps)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? OtherNames { get; set; } // not init: the generated reader refuses that
    }

    internal sealed record AutomationBatchStep(
        string? Id,
        string? Command,
        string? Input,
        string? Output,
        string? Password,
        int? Page,
        int? Dpi,
        string? Text,
        bool? CaseSensitive,
        bool? ConfirmDestructive,
        bool? AllowDecrypt,
        bool? Flatten,
        string[]? Field,
        Dictionary<string, string>? Fields,
        string? Type,
        string? Name,
        string? Rect,
        string? Value,
        string[]? Option,
        bool? AllowFindings,
        bool? IgnorePermissions,
        bool? ForAccessibility,
        bool? KeepAttachments = null,   // #1572 — redaction.apply opt-out of attachment removal
                                        // #1586 — "standard" (the default) or "maximum". A batch run is
                                        // unattended, so the profile it ran under has to be in the report.
        string? Profile = null)
    {
        /// <summary>The names in the file that are none of the settings above.</summary>
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? OtherNames { get; set; } // not init: the generated reader refuses that

        /// <summary>The settings with a value, by their names in the file, without id, command and input.</summary>
        internal IEnumerable<string> GivenSettings()
        {
            (string Name, object? Value)[] all =
            [
                ("output", Output), ("password", Password), ("page", Page), ("dpi", Dpi), ("text", Text),
                ("caseSensitive", CaseSensitive), ("confirmDestructive", ConfirmDestructive),
                ("allowDecrypt", AllowDecrypt), ("flatten", Flatten), ("field", Field), ("fields", Fields),
                ("type", Type), ("name", Name), ("rect", Rect), ("value", Value), ("option", Option),
                ("allowFindings", AllowFindings), ("ignorePermissions", IgnorePermissions),
                ("forAccessibility", ForAccessibility), ("keepAttachments", KeepAttachments), ("profile", Profile),
            ];
            return all.Where(setting => setting.Value is not null).Select(setting => setting.Name);
        }
    }

    internal sealed record AutomationBatchReport(
        int SchemaVersion,
        DateTimeOffset GeneratedUtc,
        string OverallStatus,
        int PassedCount,
        int CompletedCount,
        IReadOnlyList<AutomationBatchStepReport> Steps);

    internal sealed record AutomationBatchStepReport(
        string Id,
        string Command,
        string Status,
        int ExitCode,
        long ElapsedMs,
        JsonElement? Result,
        AutomationStepError? Error);

    internal sealed record AutomationStepError(string Code, string Category, string Message);

    /// <summary>
    /// One line of the <c>--progress</c> stream. Both events share this shape; the members a
    /// <c>step-start</c> has no value for stay null and are dropped by
    /// <c>WhenWritingNull</c>, so the emitted bytes are unchanged from the two anonymous types
    /// this replaced. <b>Order is the wire format</b> — reorder these and every consumer's
    /// golden output moves.
    /// </summary>
    internal sealed record AutomationProgressEvent(
        string Type,
        DateTimeOffset TimestampUtc,
        int Ordinal,
        int Total,
        string Id,
        string? Command,
        string? Status = null,
        long? ElapsedMs = null,
        string? ErrorCode = null);

    // The per-step result shapes. Each was an anonymous type; the declaration order below IS
    // the key order each step emits, and is what the golden batch reports pin.
    internal sealed record InfoStepResult(
        string InputPath, string Version, int PageCount, bool Encrypted, DocumentMetadataInfo Metadata);

    internal sealed record TextStepResult(
        string InputPath, int PageCount, IReadOnlyList<TextPageResult> Pages);

    internal sealed record RenderStepResult(
        string InputPath, string OutputPath, int PageNumber, int Dpi, int Width, int Height);

    internal sealed record FillFormStepResult(
        string InputPath, string OutputPath, int UpdatedFieldCount, bool Flattened);

    internal sealed record AddFieldStepResult(
        string InputPath, string OutputPath, string FieldName, string FieldType, int PageNumber);

    internal sealed record RedactionStepResult(
        string InputPath, string OutputPath, int RedactedOccurrenceCount, bool CaseSensitive,
        IReadOnlyList<string> CarrierNotes,
        IReadOnlyList<RedactionAttachmentResult> Attachments,
        // #1586 — the profile that ran, what it removed whole, and whether the
        // output is still accessible and interactive.
        string Profile = "Standard",
        IReadOnlyList<string>? ProfileRemovals = null,
        bool AccessibilityRemoved = false);

    /// <summary>
    /// One attachment a redaction step removed or kept (#1572).
    /// <c>disposition</c> is <c>Removed</c>, <c>KeptTermNotFound</c>,
    /// <c>KeptTermRemoved</c>, <c>KeptNotClean</c> or <c>KeptNotChecked</c>.
    /// </summary>
    internal sealed record RedactionAttachmentResult(
        string Name, long? SizeBytes, string Location, string Disposition, string? Detail);

    internal sealed record AuditStepResult(
        string InputPath, int HitCount, AuditStepHit[] Hits);

    internal sealed record AuditStepHit(
        int PageNumber, string Text, string HiddenBy, double[] Bbox);
}
