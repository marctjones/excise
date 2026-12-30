using System.CommandLine;
using System.Text.Json;
using Excise.Objects.IO;

namespace Excise.RenderTools;

partial class Program
{
    /// <summary>
    /// <c>Excise.RenderTools save-losses &lt;pdf-or-dir&gt;... --out results.jsonl</c>
    ///
    /// <para>#2691: save each PDF unchanged, take its pages into a new file and reduce its size, and list what
    /// the written files lost or changed, as qpdf reads them. One JSON line for each file and way of writing.
    /// The PDFs are only read; copies go to a private temporary directory and are deleted at once.</para>
    /// </summary>
    static Command CreateSaveLossesCommand()
    {
        var inputs = new Argument<string[]>("inputs") { Description = "PDF files or directories of PDFs", Arity = ArgumentArity.OneOrMore };
        var outOption = new Option<FileInfo>("--out") { Description = "JSON lines to write", Required = true };
        var parallelOption = new Option<int>("--parallel") { Description = "Files at a time", DefaultValueFactory = _ => 4 };
        var timeoutOption = new Option<int>("--timeout-s") { Description = "Give up on one way of writing one file after this long", DefaultValueFactory = _ => 120 };
        var command = new Command("save-losses", "List what saving PDFs loses, compared by qpdf (#2691)") { inputs, outOption, parallelOption, timeoutOption };
        command.SetAction(parsed =>
        {
            var passwords = ResolveDefaultPasswordManifest(null, optOut: false);
            var files = parsed.GetValue(inputs)!.SelectMany(ResolvePdfInputs).Distinct().ToList();
            var timeout = TimeSpan.FromSeconds(parsed.GetValue(timeoutOption));
            using var output = new StreamWriter(parsed.GetValue(outOption)!.FullName);
            var counts = new SortedDictionary<string, int>();
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = parsed.GetValue(parallelOption) }, file =>
            {
                foreach (var route in new[] { SaveRoutes.Save, SaveRoutes.Extract, SaveRoutes.Reduce })
                {
                    var (status, detail, differences) = FindSaveLosses(route, file, PasswordFor(passwords, file), timeout);
                    lock (output)
                    {
                        output.WriteLine(JsonSerializer.Serialize(new
                        {
                            file,
                            route = route.Name,
                            status,
                            detail,
                            differences = differences.Select(d => new { change = d.Change.ToString(), d.Path, d.Detail }),
                        }));
                        output.Flush();
                        var key = $"{route.Name}: {status}";
                        counts[key] = counts.GetValueOrDefault(key) + 1;
                    }
                }
            });
            foreach (var (key, count) in counts)
                Console.WriteLine($"{count,6}  {key}");
        });
        return command;
    }

    private static (string Status, string? Detail, List<SaveDifference> Differences) FindSaveLosses(
        SaveRoute route, string file, string? password, TimeSpan timeout)
    {
        var directory = Directory.CreateDirectory(Path.Combine(PrivateTemp.Root, "save-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            try { SaveRoutes.Open(File.ReadAllBytes(file), password).Dispose(); }
            catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex)) { return ("excise cannot open it", ex.Message, []); }

            bool damaged;
            try
            {
                using var original = QpdfObjects.Load(file, password, decode: false);
                damaged = original.HasWarnings;
            }
            catch (InvalidDataException ex) { return ("qpdf cannot read it", ex.Message, []); }

            var work = Task.Run(() => SaveRoutes.Run(route, file, password, directory));
            if (!work.Wait(timeout))
                return ("timed out", null, []);
            var status = work.Result.Count == 0 ? "same" : "different";
            return (damaged ? status + ", damaged original" : status, null, work.Result);
        }
        catch (AggregateException ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex.InnerException!))
        {
            return ("failed", $"{ex.InnerException!.GetType().Name}: {ex.InnerException.Message}", []);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { /* a timed-out write may still use it; the parent goes at exit */ }
        }
    }
}
