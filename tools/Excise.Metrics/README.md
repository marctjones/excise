# Code metrics

Command-line tool that prints, per function and per type:

- lines
- cyclomatic complexity
- nesting depth
- parameter count
- how many outside types the function or type touches
- Halstead measures (distinct and total operators and operands, volume, difficulty, effort)
- maintainability index

`Microsoft.CodeAnalysis.Metrics` is the .NET command-line metrics tool. It has no public API, and its XML report does not include nesting, parameter count, or Halstead measures. This tool scans the same shipping C# as the ownership suite with Roslyn and computes every measure listed above. Maintainability uses Visual Studio's published 0–100 formula.

Current findings are listed. The tool exits 0. Crossing a measure is a review candidate, not a build failure.

```bash
dotnet run --project tools/Excise.Metrics
dotnet run --project tools/Excise.Metrics -- --out logs/code-metrics.md
```

Agents: [`skills/excise-code-metrics/SKILL.md`](../../skills/excise-code-metrics/SKILL.md).

`Excise.Repository.Tests` lists the same worst functions, types, and modules:

```bash
dotnet test --project Excise.Repository.Tests
```
