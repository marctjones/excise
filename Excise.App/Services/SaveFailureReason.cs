using System;
using System.IO;
using Excise.Core.Parsing;

namespace Excise.App.Services;

/// <summary>
/// Turns a save exception into the sentence the status bar shows (#1989): what failed,
/// why in plain words, that the edits are kept, and what to do next. The exception's own
/// text stays available behind Details.
/// </summary>
internal static class SaveFailureReason
{
    private const string PickAnotherPlace = "Edits are kept; choose Save As to pick another place.";

    internal static string Describe(string targetPath, Exception exception)
    {
        var name = Path.GetFileName(targetPath);
        return exception switch
        {
            // The document refused content before writing anything (#1671 unencodable text,
            // #1978 overflowing typewriter text). Its message already names the edit and the
            // fix; another place would fail the same way.
            ArgumentException argument =>
                $"Could not save {name}: {TrimParameterSuffix(argument.Message)} Nothing was written and edits are kept.",
            // Another place would not help: the protected attachments need the password (#2742).
            PdfEncryptionNotSupportedException locked =>
                $"Could not save {name}: {locked.Message} Nothing was written and edits are kept.",
            DocumentChangedDuringSaveException =>
                $"{name} was saved without your last change, which was made during the save. Save again to include it.",
            _ => $"Could not save {name}: {PlainReason(exception)}. {PickAnotherPlace}",
        };
    }

    /// <summary>The full diagnostic text for the Details disclosure.</summary>
    internal static string Details(Exception exception) => $"{exception.GetType().Name}: {exception.Message}";

    private static string PlainReason(Exception exception) => exception switch
    {
        UnauthorizedAccessException => "you do not have permission to write there",
        DirectoryNotFoundException => "that folder no longer exists",
        PathTooLongException => "the file name or folder path is too long",
        IOException io when IsDiskFull(io) => "the disk is full",
        IOException => "the file could not be written (it may be open in another program, changed on disk, or on a drive that is unavailable)",
        _ => "an unexpected error stopped the save",
    };

    // ERROR_HANDLE_DISK_FULL / ERROR_DISK_FULL on Windows, ENOSPC elsewhere.
    private static bool IsDiskFull(IOException exception) =>
        (exception.HResult & 0xFFFF) is 0x27 or 0x70 or 28;

    // ArgumentException appends " (Parameter 'name')" to its message.
    private static string TrimParameterSuffix(string message)
    {
        var index = message.IndexOf(" (Parameter '", StringComparison.Ordinal);
        var trimmed = (index >= 0 ? message[..index] : message).Trim();
        return trimmed.EndsWith('.') ? trimmed : trimmed + ".";
    }
}
