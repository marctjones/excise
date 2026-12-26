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
Current known offenders are listed in `KnownOffenders.cs` and do not fail the suite.
A new finding that is not on that list fails.

```bash
dotnet test --project Excise.Repository.Tests
```
