using System.Text.Json;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Parsing;

namespace Excise.Pages;

/// <summary>Opens one PDF and answers its page sizes, labels and restrictions.</summary>
internal static class PageOpen
{
    internal static Message Answer(PageProgram program, PageQuestion asked, Message question)
    {
        if (asked.WholeNumber("version") != PageProgram.FormatVersion)
            return program.Fail("unsupported");
        if (question.RestWasTooLarge)
            return program.Fail("too-large");
        if (program.Opened)
            throw new InvalidDataException("A file is already open.");
        program.Opened = true;

        List<(double Width, double Height)> sizes;
        try
        {
            program.FileOrNull = OpenedFile.Open(question.Rest, asked.TextOrNull("password"));
            if (program.Document.PageCount > PageProgram.MaxPages)
                return program.Fail("too-large");
            sizes = PageSizes(program, program.Document);
        }
        catch (PdfPasswordException ex)
        {
            return program.Fail("password", ex);
        }
        catch (PdfEncryptionNotSupportedException ex)
        {
            return program.Fail("unsupported", ex);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return program.Fail("damaged", ex);
        }

        if (sizes.Count == 0)
            return program.Fail("damaged");
        if (sizes.Exists(size => size.Width >= PageProgram.MaxPageSide || size.Height >= PageProgram.MaxPageSide))
            return program.Fail("too-large");

        var labels = Labels(program);
        program.File.Sizes = sizes;
        program.File.Labels = labels;
        var canChange = Can(program, "changes", file => file.CanChange);
        var canUnrestrict = Can(program, "unrestrict", file => file.CanUnrestrict);
        return PageProgram.Ok(json =>
        {
            WritePages(json, sizes, labels);
            json.WriteString("program", $"excise {PageProgram.Version}");

            // Said and not enforced: the caller decides what to do about it.
            var allowed = program.Document.EffectivePermissions;
            json.WriteStartArray("restricted");
            if (!allowed.Allows(DocumentAction.Extract))
                json.WriteStringValue("copy");
            if (!allowed.Allows(DocumentAction.Print))
                json.WriteStringValue("print");
            if (!allowed.Allows(DocumentAction.Annotate))
                json.WriteStringValue("annotate");
            if (!allowed.Allows(DocumentAction.FillForms))
                json.WriteStringValue("fill");
            if (!allowed.Allows(DocumentAction.AssembleDocument))
                json.WriteStringValue("arrange");
            json.WriteEndArray();
            json.WriteBoolean("turns", true);
            if (canChange)
            {
                json.WriteStartArray("changes");
                json.WriteStringValue("highlight");
                json.WriteStringValue("note");
                json.WriteEndArray();
            }
            if (canUnrestrict)
                json.WriteBoolean("unrestrict", true);
        });
    }

    /// <summary>The sizes of the pages, and their labels when the file has any.</summary>
    internal static void WritePages(Utf8JsonWriter json, IReadOnlyList<(double Width, double Height)> sizes, IReadOnlyList<string>? labels)
    {
        json.WriteStartArray("pages");
        foreach (var (width, height) in sizes)
        {
            json.WriteStartArray();
            json.WriteNumberValue(width);
            json.WriteNumberValue(height);
            json.WriteEndArray();
        }
        json.WriteEndArray();
        if (labels == null)
            return;
        json.WriteStartArray("labels");
        foreach (var label in labels)
            json.WriteStringValue(label);
        json.WriteEndArray();
    }

    private static bool Can(PageProgram program, string what, Func<OpenedFile, bool> can)
    {
        try
        {
            return can(program.File);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            program.Log(what, ex);
            return false;
        }
    }

    private static string[]? Labels(PageProgram program)
    {
        try
        {
            var labels = new string[program.Document.PageCount];
            var any = false;
            for (var number = 1; number <= program.Document.PageCount; number++)
            {
                var label = program.Document.GetPageLabel(number);
                if (string.IsNullOrEmpty(label))
                {
                    labels[number - 1] = "";
                    continue;
                }
                any = true;
                labels[number - 1] = string.Concat(label.EnumerateRunes().Take(PageProgram.MaxLabelLength));
            }
            return any ? labels : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            program.Log("labels", ex);
            return null;
        }
    }

    private static List<(double Width, double Height)> PageSizes(PageProgram program, PdfDocument document)
    {
        var sizes = new List<(double, double)>(document.PageCount);
        for (var number = 1; number <= document.PageCount; number++)
        {
            try
            {
                var page = document.GetPage(number);
                sizes.Add((page.VisualWidth * page.UserUnit, page.VisualHeight * page.UserUnit));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Its place is kept, so that the pages after it keep their numbers. Drawing it says "failed".
                program.Log($"page {number}", ex);
                sizes.Add((612, 792));
            }
        }
        return sizes;
    }
}
