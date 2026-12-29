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
        CreateCopyBenchCutCommand(),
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

    /// <summary>
    /// <c>copy-bench cut --selections TSV DIR</c>: for a reader that copied plain text only, writes the partial
    /// selections next to the whole documents, <c>source.program.all.txt</c>.
    /// </summary>
    private static Command CreateCopyBenchCutCommand()
    {
        var directory = new Argument<DirectoryInfo>("directory") { Description = "What one reader copied" };
        var selections = new Option<FileInfo>("--selections") { Description = "The partial selections", Required = true };
        var command = new Command("cut", "Cut the partial selections out of whole plain-text copies") { directory, selections };
        command.SetAction(parsed =>
        {
            var parts = CopySelection.Read(parsed.GetValue(selections)!.FullName);
            foreach (var file in parsed.GetValue(directory)!.EnumerateFiles($"*.{CopySelection.All}.txt").OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                var whole = CopyCase.Parse(Path.GetFileNameWithoutExtension(file.Name));
                foreach (var part in parts.Where(part => part.Source == whole.Source))
                {
                    try
                    {
                        File.WriteAllText(Path.Combine(file.DirectoryName!, (whole with { Selection = part.Name }).FileName + ".txt"),
                            part.Cut(File.ReadAllText(file.FullName)));
                    }
                    catch (InvalidDataException ex)
                    {
                        Console.Error.WriteLine($"left out: {file.Name}, {part.Name}: {ex.Message}");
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
    /// <c>copy-bench score --sources DIR --copies DIR --selections TSV --documents TSV --out DIR [--earlier results.tsv]</c>.
    /// The sources are pandoc JSON files, <c>source.json</c>. The copies have a directory for each reader,
    /// with <c>source.program.selection.html.json</c> and <c>.rtf.json</c>, also from pandoc, and <c>.txt</c>.
    /// </summary>
    private static Command CreateCopyBenchScoreCommand()
    {
        var sources = new Option<DirectoryInfo>("--sources") { Description = "The sources, as pandoc JSON", Required = true };
        var copies = new Option<DirectoryInfo>("--copies") { Description = "A directory of copies for each reader", Required = true };
        var selections = new Option<FileInfo>("--selections") { Description = "The partial selections", Required = true };
        var kindsFile = new Option<FileInfo>("--documents") { Description = "The kind of each source", Required = true };
        var output = new Option<DirectoryInfo>("--out") { Description = "Where the results go", Required = true };
        var earlier = new Option<FileInfo?>("--earlier") { Description = "The results.tsv of a run to compare with" };
        var command = new Command("score", "Score copies against their sources") { sources, copies, selections, kindsFile, output, earlier };
        command.SetAction(parsed =>
        {
            var parts = CopySelection.Read(parsed.GetValue(selections)!.FullName);
            var documents = parsed.GetValue(sources)!.EnumerateFiles("*.json")
                .ToDictionary(file => Path.GetFileNameWithoutExtension(file.Name), file => CopiedDocument.FromPandoc(File.ReadAllText(file.FullName)));
            var kinds = File.ReadLines(parsed.GetValue(kindsFile)!.FullName).Where(line => line.Length > 0 && line[0] != '#')
                .Select(line => line.Split('\t')).ToDictionary(cells => cells[0]);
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
                    // "parts": the PDF has other text around the source's, so a copy of the whole can't be scored.
                    if (copied.Selection == CopySelection.All && kinds[copied.Source] is [_, _, var notes] && notes.Split(' ').Contains("parts")) continue;
                    var source = documents[copied.Source];
                    if (copied.Selection != CopySelection.All)
                    {
                        var part = parts.Single(p => (p.Source, p.Name) == (copied.Source, copied.Selection));
                        source = source.Part(part.From, part.To);
                    }
                    // Where a reader copied plain text only, a paste has no lists, tables, bold text or links at all.
                    var plain = !new[] { "rtf", "html" }.Any(f => File.Exists(Path.Combine(reader.FullName, $"{copied.FileName}.{f}.json")));
                    var content = File.ReadAllText(file.FullName);
                    var score = CopyScore.Of(
                        source, format == "txt" ? CopiedDocument.FromPlainText(content) : CopiedDocument.FromPandoc(content), plain || format != "txt");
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
                results, parts, kinds.ToDictionary(kind => kind.Key, kind => kind.Value[1] + (kind.Value is [_, _, var notes] && notes.Split(' ').Contains("real") ? ", real" : ", made")), parsed.GetValue(earlier) is { } before ? CopyResult.Read(before.FullName) : null));
        });
        return command;
    }
}
