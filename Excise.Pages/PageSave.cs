namespace Excise.Pages;

/// <summary>Gives the file with the changes that hold.</summary>
internal static class PageSave
{
    internal static Message Answer(PageProgram program)
    {
        var file = program.File;
        // Without a change every byte stays.
        if (!file.HasChanges)
            return PageProgram.Ok(json => json.WriteString("signatures", file.Signatures), file.Original);

        // Written anew, and only what the document still uses, so what was removed or replaced is not in it. Written
        // twice: first to learn the length, which goes before the file. Holding a file of 490 MB as well took 1.5 GB.
        using var counted = new CountedStream(null);
        file.Document.Save(counted);
        return counted.Length > PageProgram.MaxSavedBytes
            ? program.Fail("too-large")
            : PageProgram.Ok(json => json.WriteString("signatures", file.Signatures)) with
            {
                RestLength = counted.Length,
                WriteRest = file.Document.Save,
            };
    }
}
