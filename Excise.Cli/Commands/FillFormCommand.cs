using System.CommandLine;

namespace Excise.Cli.Commands;

/// <summary>
/// Builds the command-line adapter for assigning and optionally flattening AcroForm values.
/// </summary>
internal static class FillFormCommand
{
    internal static Command Create()
    {
        var inputArg = new Argument<FileInfo>("input") { Description = "Input PDF file" };
        var outputArg = new Argument<FileInfo>("output") { Description = "Output PDF path" };
        var fieldOption = new Option<string[]>("--field", "-f")
        {
            Description = "Field assignment in the form 'FullName=Value'. May be repeated for multiple fields.",
            AllowMultipleArgumentsPerToken = false,
        };
        var addInstanceOption = new Option<string[]>("--add-instance")
        {
            Description = "Dynamic XFA forms: add an instance of the repeating subform this SOM expression names, after its last one. May be repeated.",
            AllowMultipleArgumentsPerToken = false,
        };
        var removeInstanceOption = new Option<string[]>("--remove-instance")
        {
            Description = "Dynamic XFA forms: remove the instance of a repeating subform this SOM expression names (e.g. form1.Page1.Row[2]). May be repeated: every index names an instance the form has on open. Removals run before additions, additions before values.",
            AllowMultipleArgumentsPerToken = false,
        };
        var flattenOption = new Option<bool>("--flatten")
        {
            Description = "Bake values into page content and remove the form (non-interactive output)",
            DefaultValueFactory = _ => false,
        };

        var ignorePermissionsOption = CliPermissionOptions.CreateIgnorePermissionsOption();
        var command = new Command(
            "fill-form",
            "Set AcroForm field values and save (optionally flatten to baked content)")
        {
            inputArg, outputArg, fieldOption, addInstanceOption, removeInstanceOption, flattenOption, ignorePermissionsOption
        };

        command.SetAction(parseResult =>
        {
            var input = parseResult.GetValue(inputArg)!;
            var output = parseResult.GetValue(outputArg)!;
            var fields = parseResult.GetValue(fieldOption);
            var flatten = parseResult.GetValue(flattenOption);
            var ignorePermissions = parseResult.GetValue(ignorePermissionsOption);
            if (!input.Exists)
            {
                Console.Error.WriteLine($"File not found: {input.FullName}");
                return 1;
            }

            var addInstances = parseResult.GetValue(addInstanceOption) ?? Array.Empty<string>();
            var removeInstances = parseResult.GetValue(removeInstanceOption) ?? Array.Empty<string>();
            if ((fields == null || fields.Length == 0) && addInstances.Length == 0 && removeInstances.Length == 0)
            {
                Console.Error.WriteLine("At least one --field name=value assignment, --add-instance or --remove-instance is required.");
                return 1;
            }

            try
            {
                var result = FormMutationHandler.Fill(new FillFormRequest(
                    input.FullName,
                    output.FullName,
                    fields ?? Array.Empty<string>(),
                    flatten,
                    ignorePermissions,
                    addInstances,
                    removeInstances));
                Console.WriteLine($"Set {result.UpdatedFieldCount} field value(s){(flatten ? " (flattened)" : "")}");
                Console.WriteLine($"Output: {result.OutputPath}");
                foreach (var note in result.XfaNotes)
                    Console.Error.WriteLine($"Warning: {note}");
                return 0;
            }
            #pragma warning disable CA1031 // process boundary: every failure, out of memory included, prints an error and exits non-zero (#1679)
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return 1;
            }
            #pragma warning restore CA1031
        });

        return command;
    }
}
