using System.Text.Json;

namespace Excise.Pages;

/// <summary>Gives the file with the changes that hold.</summary>
internal static class PageSave
{
    internal static Message Answer(PageProgram program, PageQuestion asked)
    {
        var file = program.File;
        if (asked.IsTrue("unrestrict"))
        {
            // Never the file as it is in place of the copy: the person would pass on the wrong one.
            return !file.CanUnrestrict
                ? program.Fail("unsupported")
                : Written(program, file.SaveUnrestricted, json =>
                {
                    json.WriteString("signatures", file.SignaturesUnrestricted);
                    json.WriteBoolean("unrestricted", true);
                });
        }

        // Without a change every byte stays.
        if (!file.HasChanges)
            return PageProgram.Ok(json => json.WriteString("signatures", file.Signatures), file.Original);

        return Written(program, file.Save, json =>
        {
            json.WriteString("signatures", file.Signatures);
            if (file.LeavesOldWords)
                json.WriteBoolean("old-content", true);
        });
    }

    /// <remarks>
    /// Written twice: first to learn the length, which goes before the file. Holding a file of 490 MB as well took 1.5 GB.
    /// </remarks>
    private static Message Written(PageProgram program, Action<Stream> write, Action<Utf8JsonWriter> answer)
    {
        using var counted = new CountedStream(null);
        write(counted);
        return counted.Length > PageProgram.MaxSavedBytes
            ? program.Fail("too-large")
            : PageProgram.Ok(answer) with { RestLength = counted.Length, WriteRest = write };
    }
}
