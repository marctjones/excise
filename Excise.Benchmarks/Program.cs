using BenchmarkDotNet.Running;
using Excise.Benchmarks;

// `dotnet run -c Release` runs all microbenchmarks. The maintained wrapper is:
//   bench/run-benchmarks.sh benchmarkdotnet --filter '*Render*'
BenchmarkSwitcher.FromAssembly(typeof(ExciseBenchmarks).Assembly).Run(args);
