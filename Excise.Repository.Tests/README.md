# Ownership suite

Repository tests that measure production C# for god files, god types, god functions,
types split across many partial files, and mixed feature-area ownership.

They live here so the check can run without editing the types the ownership refactors
are changing.

## Thresholds

| Measure | Reported when |
|---|---|
| File lines | more than 800 |
| Type lines, partials summed | more than 800 |
| Function lines | more than 120 |
| Partial files of one type | 5 or more |
| Distinct recorded feature areas on one type | 4 or more |

A long file that is still one job is reported. Crossing a limit is not an automatic split.
The suite advises. It writes what is new or larger than the measures in `KnownOffenders.cs` to the test
output, and no finding fails it. `--output Detailed` shows the output of a test that passed.

```bash
dotnet test --project Excise.Repository.Tests --output Detailed
```

## Code metrics

`tools/Excise.Metrics` reports, per function and per type or module: lines, cyclomatic
complexity, nesting depth, parameter count, outside types, Halstead measures, and
maintainability index. The suite lists the worst functions and types. Current findings
do not fail.

```bash
dotnet run --project tools/Excise.Metrics
```

Agents read [`skills/excise-code-metrics/SKILL.md`](../skills/excise-code-metrics/SKILL.md).
