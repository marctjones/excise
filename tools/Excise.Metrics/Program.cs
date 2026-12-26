using Excise.Metrics;

var root = MetricsScanner.FindCheckoutRoot();
string? output = null;
var worst = 15;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--root" when i + 1 < args.Length:
            root = Path.GetFullPath(args[++i]);
            break;
        case "--out" when i + 1 < args.Length:
            output = args[++i];
            break;
        case "--worst" when i + 1 < args.Length && int.TryParse(args[++i], out var parsed) && parsed > 0:
            worst = parsed;
            break;
        case "--help":
        case "-h":
            Console.WriteLine("dotnet run --project tools/Excise.Metrics -- [--root <checkout>] [--out <report.md>] [--worst <n>]");
            Console.WriteLine("Prints lines, cyclomatic complexity, nesting, parameter count, outside types, Halstead measures, and maintainability index per function and per type.");
            Console.WriteLine("Current findings are listed. The tool exits 0.");
            return 0;
        default:
            Console.Error.WriteLine($"unknown argument: {args[i]}");
            return 2;
    }
}

var snapshot = MetricsScanner.ScanShipping(root);
var report = MetricsReport.Format(snapshot, worst);
if (output is not null)
{
    var directory = Path.GetDirectoryName(Path.GetFullPath(output));
    if (!string.IsNullOrEmpty(directory))
        Directory.CreateDirectory(directory);
    File.WriteAllText(output, report);
}

Console.WriteLine("worst functions and types");
Console.WriteLine(MetricsReport.Header);
foreach (var line in MetricsReport.ListingLines(snapshot, worst))
    Console.WriteLine(line);

Console.WriteLine();
Console.WriteLine("functions");
Console.WriteLine(MetricsReport.Header);
foreach (var row in snapshot.Functions)
    Console.WriteLine(row.Line);

Console.WriteLine();
Console.WriteLine("types");
Console.WriteLine(MetricsReport.Header);
foreach (var row in snapshot.Types)
    Console.WriteLine(row.Line);

Console.WriteLine();
Console.WriteLine("modules");
Console.WriteLine(MetricsReport.Header);
foreach (var row in snapshot.Modules)
    Console.WriteLine(row.Line);

if (output is not null)
{
    Console.WriteLine();
    Console.WriteLine($"wrote {output}");
}

return 0;
