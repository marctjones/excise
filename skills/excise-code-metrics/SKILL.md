---
name: excise-code-metrics
description: Measure Excise functions and types for lines, cyclomatic complexity, nesting, parameter count, outside types, Halstead measures, and maintainability. Use when reviewing god modules, ownership splits, complexity, or when asked to check code metrics.
---

# Excise code metrics

Run the repository metrics command and read its listing. Current findings are review candidates. They do not fail the build.

## When to run

Run the command when:

- Marc asks for code metrics, complexity, or maintainability
- a god-module or ownership review needs measures for a function or type
- a change may have made a function or type harder to maintain, and the review needs numbers

Do not run it as a commit, merge, or push gate. Do not turn a high measure into a build failure. Do not treat length or complexity alone as an order to split a type. Architecture says metrics identify review candidates; responsibility and ownership determine the refactor.

## Command

From the checkout root:

```bash
dotnet run --project tools/Excise.Metrics
```

Optional:

```bash
dotnet run --project tools/Excise.Metrics -- --worst 25
dotnet run --project tools/Excise.Metrics -- --out logs/code-metrics.md
```

The scan covers shipping C# except LibJpeg. The process exits 0 after a successful scan, including when current functions and types already have poor measures.

`dotnet test --project Excise.Repository.Tests` lists the same worst functions, types, and modules. Prefer the `dotnet run` command when you need every function and type.

## How to read the output

The first lines are counts: `functions`, `types`, `modules`.

Then a `worst functions and types` section, then every function, every type, and every module.

Each data row is tab-separated:

| Column | Meaning |
|---|---|
| `kind` | `function`, `type`, or `module` |
| `name` | function, type, or project name |
| `location` | `path:line` for a function; files for a type |
| `lines` | declaration lines |
| `cyclomatic` | decision paths; higher is harder to test |
| `nesting` | deepest nested control construct |
| `parameters` | parameter count; for a type, the largest member count |
| `outside_types` | distinct outside types the function or type touches |
| `halstead_n1` `halstead_n2` | distinct operators and operands |
| `halstead_N1` `halstead_N2` | total operators and operands |
| `halstead_volume` `halstead_difficulty` `halstead_effort` | derived Halstead measures |
| `maintainability` | Visual Studio index, 0–100; higher is easier to maintain |

Worst rows are tagged `worst-function-mi`, `worst-function-cc`, `worst-type-mi`, `worst-type-cc`, or `module`.

Maintainability bands from Visual Studio: 20–100 good, 10–19 moderate, 0–9 low. Use them to pick review order. Do not fail the work because a current finding sits in a low band.

A long one-job type, such as the content-stream walker, can stay. Report the measures and say whether the type still owns one job.
