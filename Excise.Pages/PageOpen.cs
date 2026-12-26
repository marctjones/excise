using System.Text.Json;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Parsing;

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
            program.DocumentOrNull = PdfDocument.Open(question.Rest, new PdfOpenOptions { UserPassword = asked.TextOrNull("password") });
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

        return PageProgram.Ok(json =>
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
            json.WriteString("program", $"excise {PageProgram.Version}");

            // Said and not enforced: the caller decides what to do about it.
            var allowed = program.Document.EffectivePermissions;
            json.WriteStartArray("restricted");
            if (!allowed.Allows(DocumentAction.Extract))
                json.WriteStringValue("copy");
            if (!allowed.Allows(DocumentAction.Print))
                json.WriteStringValue("print");
            json.WriteEndArray();
            WriteLabels(program, json);
            json.WriteBoolean("turns", true);
        });
    }

    private static void WriteLabels(PageProgram program, Utf8JsonWriter json)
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
            if (!any)
                return;

            json.WriteStartArray("labels");
            foreach (var label in labels)
                json.WriteStringValue(label);
            json.WriteEndArray();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            program.Log("labels", ex);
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
