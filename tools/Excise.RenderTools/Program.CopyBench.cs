using System.CommandLine;
using System.Text;
using Excise.Core.Document;
using Excise.RenderTools.CopyBench;

namespace Excise.RenderTools;

// bench/run-copy-bench.sh drives these verbs; LibreOffice and pandoc run between them (#2767).
partial class Program
{
    static Command CreateCopyBenchCommand() => new("copy-bench", "Score copied text against the document it came from (#2767)")
    {
        CreateCopyBenchCopyCommand(),
        CreateCopyBenchNumberCommand(),
        CreateCopyBenchScoreCommand(),
    };

    /// <summary>
    /// <c>copy-bench copy --pdfs DIR --selections TSV --out DIR</c>: for each <c>source.program.pdf</c>, writes
    /// what Copy puts on the clipboard as <c>source.program.selection.html</c>, <c>.rtf</c> and <c>.txt</c>.
    /// </summary>
    private static Command CreateCopyBenchCopyCommand()
    {
        var pdfs = new Option<DirectoryInfo>("--pdfs") { Description = "PDFs named source.program.pdf", Required = true };
        var selections = new Option<FileInfo>("--selections") { Description = "The partial selections", Required = true };
        var output = new Option<DirectoryInfo>("--out") { Description = "Where the copied files go", Required = true };
        var command = new Command("copy", "Copy from each PDF as the app does") { pdfs, selections, output };
        command.SetAction(parsed =>
        {
            var parts = CopySelection.Read(parsed.GetValue(selections)!.FullName);
            var directory = parsed.GetValue(output)!;
            directory.Create();
            foreach (var pdf in parsed.GetValue(pdfs)!.EnumerateFiles("*.pdf").OrderBy(file => file.Name, StringComparer.Ordinal))
            {
                var name = Path.GetFileNameWithoutExtension(pdf.Name);
                using var document = PdfDocument.Open(pdf.FullName);
                var excise = new ExciseCopy(document);
                Write(CopySelection.All, excise.All);
                foreach (var part in parts.Where(part => part.Source == name.Split('.')[0]))
                    Write(part.Name, () => excise.Part(part));

                void Write(string selection, Func<(string Html, string Rtf, string Text)> copy)
                {
                    var file = Path.Combine(directory.FullName, CopyCase.Parse($"{name}.{selection}").FileName);
                    try
                    {
                        var (html, rtf, text) = copy();
                        File.WriteAllText(file + ".html", html);
                        File.WriteAllText(file + ".rtf", rtf, Encoding.ASCII);
                        File.WriteAllText(file + ".txt", text);
                    }
                    catch (InvalidDataException ex)
                    {
                        Console.Error.WriteLine($"left out: {pdf.Name}, {selection}: {ex.Message}");
                    }
                }
            }
        });
        return command;
    }

    /// <summary><c>copy-bench number DIR</c>: see <see cref="PagesNumbering"/>. Changes the .docx files in place.</summary>
    private static Command CreateCopyBenchNumberCommand()
    {
        var directory = new Argument<DirectoryInfo>("directory") { Description = "The .docx files that Pages saved" };
        var command = new Command("number", "Write out the list numbers that Pages shows, for pandoc") { directory };
        command.SetAction(parsed =>
        {
            foreach (var docx in parsed.GetValue(directory)!.EnumerateFiles("*.docx")) PagesNumbering.WriteOut(docx.FullName);
        });
        return command;
    }

    /// <summary>
    /// <c>copy-bench score --sources DIR --copies DIR --selections TSV --out DIR [--earlier results.tsv]</c>.
    /// The sources are pandoc JSON files, <c>source.json</c>. The copies have a directory for each reader,
    /// with <c>source.program.selection.html.json</c> and <c>.rtf.json</c>, also from pandoc, and <c>.txt</c>.
    /// </summary>
    private static Command CreateCopyBenchScoreCommand()
    {
        var sources = new Option<DirectoryInfo>("--sources") { Description = "The sources, as pandoc JSON", Required = true };
        var copies = new Option<DirectoryInfo>("--copies") { Description = "A directory of copies for each reader", Required = true };
        var selections = new Option<FileInfo>("--selections") { Description = "The partial selections", Required = true };
        var output = new Option<DirectoryInfo>("--out") { Description = "Where the results go", Required = true };
        var earlier = new Option<FileInfo?>("--earlier") { Description = "The results.tsv of a run to compare with" };
        var command = new Command("score", "Score copies against their sources") { sources, copies, selections, output, earlier };
        command.SetAction(parsed =>
        {
            var parts = CopySelection.Read(parsed.GetValue(selections)!.FullName);
            var documents = parsed.GetValue(sources)!.EnumerateFiles("*.json")
                .ToDictionary(file => Path.GetFileNameWithoutExtension(file.Name), file => CopiedDocument.FromPandoc(File.ReadAllText(file.FullName)));
            var results = new List<CopyResult>();
            var faults = new StringBuilder("reader\tcopy\tformat\tmeasure\tfault\n");
            foreach (var reader in parsed.GetValue(copies)!.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.Ordinal))
            {
                foreach (var file in reader.EnumerateFiles().OrderBy(f => f.Name, StringComparer.Ordinal))
                {
                    var name = file.Extension == ".json" ? Path.GetFileNameWithoutExtension(file.Name) : file.Name;
                    var format = Path.GetExtension(name).TrimStart('.');
                    if (file.Extension is not (".json" or ".txt")) continue;
                    var copied = CopyCase.Parse(Path.GetFileNameWithoutExtension(name));
                    var source = documents[copied.Source];
                    if (copied.Selection != CopySelection.All)
                    {
                        var part = parts.Single(p => (p.Source, p.Name) == (copied.Source, copied.Selection));
                        source = source.Part(part.From, part.To);
                    }
                    var content = File.ReadAllText(file.FullName);
                    var score = CopyScore.Of(
                        source, format == "txt" ? CopiedDocument.FromPlainText(content) : CopiedDocument.FromPandoc(content), format != "txt");
                    results.AddRange(score.Counts.Select(count => new CopyResult(reader.Name, copied, format, count.Key, count.Value)));
                    foreach (var (measure, what) in score.Faults)
                        faults.Append(reader.Name).Append('\t').Append(copied.FileName).Append('\t').Append(format)
                            .Append('\t').Append(measure).Append('\t').Append(what).Append('\n');
                }
            }

            var directory = parsed.GetValue(output)!.FullName;
            Directory.CreateDirectory(directory);
            File.WriteAllLines(Path.Combine(directory, "results.tsv"), results.Select(r => r.ToTsv()).Prepend(CopyResult.Header));
            File.WriteAllText(Path.Combine(directory, "faults.tsv"), faults.ToString());
            File.WriteAllText(Path.Combine(directory, "summary.md"), CopyReport.Write(
                results, parts, parsed.GetValue(earlier) is { } before ? CopyResult.Read(before.FullName) : null));
        });
        return command;
    }
}
