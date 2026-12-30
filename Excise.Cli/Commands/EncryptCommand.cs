using System.CommandLine;
using Excise.Objects.Encryption;

namespace Excise.Cli.Commands;

internal static class EncryptCommand
{
    internal static Command Create()
    {
        var inputArgument = new Argument<FileInfo>("input")
        {
            Description = "Input PDF file (must not already be encrypted)",
        };
        var outputArgument = new Argument<FileInfo>("output") { Description = "Output PDF path" };
        var userPasswordOption = new Option<string?>("--user-password")
        {
            Description = "User (open) password. Omit for no password required to open the file.",
        };
        var ownerPasswordOption = new Option<string?>("--owner-password")
        {
            Description = "Owner password, which lifts the restrictions of --permissions. If omitted, the user " +
                "password is the owner password too.",
        };
        var permissionsOption = new Option<string>("--permissions")
        {
            Description = "What the copy allows without the owner password: 'all' (default), 'none', or names with " +
                $"commas between them: {PermissionList.NameList}. Or the raw /P number (ISO 32000-2 Table 22), such as -4 " +
                "for all. Anything less than all needs --owner-password, different from the user password. " +
                "Most PDF readers follow these limits, but nothing in the file forces them to.",
            DefaultValueFactory = _ => "all",
        };
        var algorithmOption = new Option<string>("--algorithm")
        {
            Description = "Encryption algorithm: 'aes256' (V=5 R=6, PDF 2.0 native, default) or " +
                "'aes128' (V=4 R=4, for readers that don't support PDF 2.0 encryption).",
            DefaultValueFactory = _ => "aes256",
        };
        var noEncryptMetadataOption = new Option<bool>("--no-encrypt-metadata")
        {
            Description = "Leave the XMP /Metadata stream unencrypted while encrypting everything else. " +
                "Default: metadata is encrypted too.",
            DefaultValueFactory = _ => false,
        };

        var command = new Command(
            "encrypt",
            "Write a password-protected copy of a PDF (AES-256 R=6 by default; AES-128 R=4 with --algorithm aes128)")
        {
            inputArgument,
            outputArgument,
            userPasswordOption,
            ownerPasswordOption,
            permissionsOption,
            algorithmOption,
            noEncryptMetadataOption,
        };

        command.SetAction(parseResult =>
        {
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputArgument)!;
            var userPassword = parseResult.GetValue(userPasswordOption);
            var ownerPassword = parseResult.GetValue(ownerPasswordOption);
            var algorithmText = parseResult.GetValue(algorithmOption)!;

            if (!input.Exists)
            {
                Console.Error.WriteLine($"File not found: {input.FullName}");
                return 1;
            }

            if (string.IsNullOrEmpty(userPassword) && string.IsNullOrEmpty(ownerPassword))
            {
                Console.Error.WriteLine(
                    "At least one of --user-password or --owner-password is required " +
                    "(otherwise there is nothing to protect).");
                return 1;
            }

            if (!TryParseAlgorithm(algorithmText, out var algorithm))
            {
                Console.Error.WriteLine($"Unknown --algorithm '{algorithmText}'. Use 'aes256' or 'aes128'.");
                return 1;
            }

            if (!PermissionList.TryParse(parseResult.GetValue(permissionsOption)!, out var permissions, out var permissionsError))
            {
                Console.Error.WriteLine($"Invalid --permissions: {permissionsError}.");
                return 1;
            }

            try
            {
                var result = EncryptionCommandHandler.Encrypt(new EncryptCommandRequest(
                    input.FullName,
                    output.FullName,
                    userPassword,
                    ownerPassword,
                    permissions,
                    algorithm,
                    EncryptMetadata: !parseResult.GetValue(noEncryptMetadataOption)));

                var revision = result.Algorithm == PdfEncryptionAlgorithm.Aes256
                    ? "V=5 R=6"
                    : "V=4 R=4";
                Console.WriteLine($"Encrypted with {algorithmText} ({revision}).");
                Console.WriteLine($"Output: {result.OutputPath}");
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

    internal static bool TryParseAlgorithm(string value, out PdfEncryptionAlgorithm algorithm)
    {
        switch ((value ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "aes256":
                algorithm = PdfEncryptionAlgorithm.Aes256;
                return true;
            case "aes128":
                algorithm = PdfEncryptionAlgorithm.Aes128;
                return true;
            default:
                algorithm = default;
                return false;
        }
    }
}
