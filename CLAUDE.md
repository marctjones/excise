# CLAUDE.md

Cross-platform PDF editor: **C# / .NET 10 / Avalonia (MVVM)**, on Windows, Linux and macOS.
The whole PDF stack is ours: `Excise.Core` (parser, writer, fonts, encryption, glyph-level
redaction), `Excise.Rendering` (SkiaSharp), `Excise.Redaction`, `Excise.Avalonia` (viewer control),
`Excise.App` (GUI), `Excise.Cli`. **Do not reintroduce PdfPig, PDFsharp or PDFtoImage.**
Architecture entry point: [`docs/architecture/README.md`](docs/architecture/README.md).
Everything not stated here is in the code, `LOCAL_GATES.md`, `CHANGELOG.md`
or GitHub Issues. Read those, not old prose.

## Where content goes

| Content | Home |
|---|---|
| Concepts, algorithms, file-format theory | Wiki |
| Research, ideas, lab notes | GitHub Discussions |
| Bugs, features, tasks | GitHub Issues |
| Code documentation, setup | Markdown in the repo |

Do not write educational or history prose into markdown files. No TODO comments and no
"Future Enhancements" sections: file an issue and reference it (`// See issue #25`). Create
issues proactively for bugs, debt, doc gaps and test gaps.

## Redaction is security-critical

Excise removes text, graphics and images from the PDF structure. A black box is only the
visual confirmation.

1. **Never** replace glyph removal with visual-only redaction, and never simplify the
   pipeline parse → filter → rebuild → replace → draw.
2. Engine lives in `Excise.Core/Redaction/` (`GlyphRemover`, `LetterFinder`,
   `OperationReconstructor`) and `Excise.Core/Content/` (`ContentStreamParser`,
   `ContentStreamWriter`). `Excise.App/Services/RedactionService.cs` only orchestrates.
3. The redaction gates (`RedactionArchitectureTests` and `RedactionOracleTests` in
   `Excise.Core.Tests/Repository/`, the `Redaction` test suites) run in the push gate and
   `test-all.sh` and have no skip flag. A local build you redact
   a real document with is a binary whose failure hurts someone, silently.
4. **A tool must not be its own oracle.** `ExtractAllText` reads only the content stream and
   has passed on leaking files three times (structure-tree `/ActualText`, XMP and outlines,
   a page our extractor cannot read). Every leak test must also assert one of:

   ```csharp
   SavedPdfLeakScanner.FindTerm(savedBytes, "SECRET").Should().BeEmpty(); // decompresses streams
   MutoolTextExtractor.ExtractPage(path, page).Should().NotContain("SECRET"); // independent tool
   InkFractionIn(after, box).Should().BeLessThan(0.001);                    // independent renderer
   ```

5. **Redaction cannot remove what extraction cannot read, and it will still report success.**
   Extraction changes are redaction-security changes; `scripts/check-extraction-parity.sh`
   guards them. A green gate means "no worse than the floors", not "no blindness".
6. **Redaction has two profiles, Standard (default everywhere) and Maximum.** The engine reads
   the option flags, never `RedactionOptions.Profile` (that is a report label). Anything that
   rebuilds a carrier policy from `CarrierScrubPolicy.Default` silently undoes Maximum.
   Carriers the engine cannot scrub are reported, never silently stripped or skipped; every
   removal is reported. Reach new carriers by walking the object graph, not by listing
   known locations.
7. **A spec default is the default.** Overriding one because "no real producer relies on it"
   shipped a redaction detector that found nothing on the most-cited failed redaction in
   existence (#1617). When consuming a content stream, audit the initial value of every
   state you track against ISO 32000-2 and pin each with a fixture that omits the operator.
   Fixtures written by the people who wrote the code cannot see an assumption they share.
8. Coordinates: PDF is bottom-left, Avalonia is top-left. Convert once at the boundary through
   `Excise.Core.Document.PdfCoordinateMapper`; name variables `pdfY` / `screenY`.
9. Removing a block must not strand later text operators without their font state; keep the
   `Tf` handling in `OperationReconstructor`. Test with real documents, sequential
   redactions and special characters (`$`, parentheses, Unicode, ligatures), not only
   synthetic happy paths. PDF operations on malformed input can hang: use cancellation
   and timeouts.

Full guidance: `REDACTION_AI_GUIDELINES.md`.

## One walk, many sinks (#992)

`Excise.Core/Content/ContentStreamWalker.cs` is the ONE content-stream state machine
(tokenizer, graphics/text state, §9.4.2 line stepping, §9.4.4 advance, font decode). A new
consumer adds a **sink**; it never adds a parser or its own text state. Two parsers drifting
apart caused most of the historic redaction defects. Sinks today: `ContentStreamParser` (bounds
for redaction), `TextExtractor` and `SkiaRenderer`, which draws from the walker's state and keeps
no graphics state of its own (#2386). Every stream it draws is walked; nested content enters a
walker frame (`ExecuteWalkedNested`).

A gate that compares excise to excise cannot see a defect excise holds consistently. Compare
against the spec or an independent tool.

Before writing a helper, parser, cache or decoder, search for an existing one with the LSP
(csharp-lsp plugin: workspace symbol search, find references, hover). Grep misses a helper with
a different name. The first query in a session can time out while `excise.sln` loads (~3 min):
retry. Symbol search matches substrings and stops at 100 results, so search specific names. If
the LSP errors or reports results "in files that git ignores", use grep.

## File Locations Quick Reference

The redaction engine is in `Excise.Core`, not the GUI project. Independent reference oracles
live in `Excise.ReferenceTools/`, a development-only project that no shipped project references
(#2367); use them and do not build new ones:

```
Excise.ReferenceTools/
    MutoolReferenceRenderer.cs
    GhostscriptReferenceRenderer.cs
    PdftocairoReferenceRenderer.cs
    PdfiumNativeReferenceRenderer.cs  # library, run out of process
    PdfBoxReferenceRenderer.cs
    PdftotextTextExtractor.cs         # second text oracle (Poppler)
    QpdfReferenceTool.cs              # structure: --check, --show-npages
Excise.Rendering/Verification/        # what the shipped app runs itself
    Mutool.cs                         # optional runtime dependency, out of process
    MutoolTextExtractor.cs            # independent text oracle (MuPDF); redaction confidence check
    ReferenceProcess.cs               # the one launch/timeout path for every external tool
```

AGPL tools (mutool) are fine as external, out-of-process references; never link or bundle them.

PDFium is never loaded in-process (native crashes cannot be caught); it runs out of process
via `Excise.RenderTools pdfium-render`. Skia-origin rasterisation differences are ACCEPTED and
registered in `tests/skia-rasterisation-register.json`; do not fix, compensate or re-triage them.

## Tests

| Command | What | When |
|---|---|---|
| `dotnet build excise.sln && dotnet test --solution excise.fast.slnf --no-build && dotnet test --project Excise.Rendering.Tests --no-build --filter-trait "Kind=Unit"` | build (warnings are errors), Core/Cli/Avalonia/Redaction tests, redaction checks, the Rendering unit tests (`Kind=Unit`, ~20 s) (~3 min) | before every push |
| `scripts/test-all.sh` | every test project, redaction floors, extraction parity (~30 min) | before merging a big change or a release; ask Marc first |

Tests run on Microsoft.Testing.Platform (`global.json`). Select tests with xunit's options:
`dotnet test --project Excise.Core.Tests --filter-class '*GlyphRemoverTests'` or
`--filter-method '*Redaction*'` (case-insensitive; repeat an option to OR it). A filter that
matches nothing exits 8, a failure. `--output Detailed` prints a line per test.

Benchmarks are not tests: nothing runs them automatically. Run one by name when Marc asks
(`bench/run-benchmarks.sh`, `bench/run-annotation-bench.sh`, `bench/reader_bench.py`, …).
There is no CI gate on `develop`; running the checks is on you. Rules that keep the suite honest:

- **Pushing:** commit everything, run the push gate above (a few minutes; slower when the
  machine is busy, so check `uptime` before blaming the tests), then
  `git push origin HEAD:develop`. Report the result in one line. After two failed attempts
  stop and report.- **Keep it small.** Do not add checks, gates, generated files, registries, selftests or
  push steps. A new check must test the product and replace something, not add a layer.
  Ask Marc before adding any testing or automation infrastructure.

- `Excise.App.Tests` is **serial by design** (`DisableTestParallelization`): parallelism races
  SkiaSharp's process-wide font manager and crashes the host (#363). Never re-enable it, and
  run it alone: CPU contention produces false reds.
- An oracle test guards its tool with `OracleTools.Require(...)`, which fails when the tool is
  missing; never `Assert.SkipUnless(tool.IsAvailable)`. Other skips carry their reason in code.
  Fixtures and corpora resolve only through `Excise.TestSupport/TestSupport/TestRepoLayout.cs`.
- Never commit while the push gate or `test-all.sh` is running.
- Test PDF corpora are gitignored under `test-pdfs/`. `scripts/check-test-prereqs.sh` reports
  what is present; fetch with `download-test-pdfs.sh`, `download-pdfjs-corpus.sh`,
  `download-pdfium-corpus.sh`. Never pin a corpus-scan result without
  `scripts/triage-corpus-nonpass.sh` first: the manifests record what excise did, including
  its bugs.
- **Encrypted corpus fixtures:** every password lives in `tests/corpus-passwords.tsv`; a test gets
  it from `Excise.TestSupport.CorpusPasswords`, never inline.

## Build and run

```bash
dotnet restore && dotnet build          # 0 warnings, 0 errors; fix warnings as they appear
dotnet format whitespace excise.sln     # the build enforces formatting (IDE0055); this fixes it
cd Excise.App && dotnet run             # add -c Release for release mode
```

Publish: `dotnet publish -c Release -r {linux-x64|win-x64|osx-x64} --self-contained true -p:PublishSingleFile=true`.
Scripts: `./build.sh`, `./build.bat`. Anything over ~30 seconds goes in a script that logs
with `tee` to `logs/`, run in a separate terminal.

### Build Failures

Run `dotnet restore` and `dotnet clean` first. Use **Microsoft's official .NET 10 SDK**, not
Homebrew's `dotnet` formula: Homebrew's runtime pack produces different PDF bytes than the
official one and breaks Native AOT publishing. `dotnet --info` must show a Base Path under
`~/.dotnet`. `global.json` accepts any installed 10.0.x SDK.

## Architecture rules

- Strict MVVM: XAML in `Views/`, state and commands in `ViewModels/` (ReactiveUI), logic in
  `Services/`. **No business logic in code-behind.** UI changes edit the XAML and bind to
  ViewModel properties.
- Services orchestrate `Excise.Core`; they own no engine logic.
- SkiaSharp and HarfBuzz ship native libraries: `Excise.Rendering` and `Excise.Avalonia` are
  not "pure managed". `Excise.Core` is.
- Encryption round-trips (a document opened encrypted saves encrypted); `/P` permissions are
  enforced at the action layer, not in the engine.

## Tasks, issues, release

### Release scope and stop conditions

For every release task, read and follow the project release skill at
[`skills/excise-release/SKILL.md`](skills/excise-release/SKILL.md).

- Optimize release work for catching **major regressions users would notice**, then ship. Before testing, agree on the candidate, previous release baseline, and a short list of critical user workflows; reuse current evidence for that exact candidate.
- Run the smallest checks that cover those workflows, plus the required push gate and package/version checks. Do not run or wait on `test-all.sh` by default, or expand into benchmarks, corpus investigations, unrelated cleanup, or manual QA that cannot reveal a major regression in the agreed workflows.
- Redaction is security-critical during redaction changes, but redaction suites are not a general release gate when the candidate does not change redaction behavior. Never change or waive redaction safeguards as part of release shortcuts.
- A benchmark slowdown alone is not a release blocker while the app remains responsive. Investigate evidence of hangs, input/render stalls, crashes, data loss, corruption, or broken core workflows.
- Do not turn a test infrastructure or telemetry defect into a product blocker. Identify it once, use valid existing evidence or a focused alternative, record the limitation, and continue. Stop investigating when the result cannot change the ship decision.
- Stop only for a reproducible major regression or concrete packaging, version, data-integrity, or relevant security failure. Track minor and unrelated findings in GitHub Issues. Once the agreed checks pass, finish the tag, packages, `main` update, publication, and authorized installation without reopening scope.

- GitHub Issues track ALL work. Labels: `gh label list`. Reference issues in code comments
  and commits (`Fixes #17`). Ideas start as Discussions.
- Backlog and roadmap are live data; never write an issue list or a count into this file.

### Current High-Priority Issues

```bash
gh issue list --label "priority: critical,priority: high" --state open
gh api repos/marctjones/excise/milestones --jq '.[] | "\(.number)\t\(.title)"'
```

- Before tagging or describing a release, follow `docs/RELEASE_CHECKLIST.md`. Feature, security and workflow changes update the
  implementation, tests, UI text, release notes, issues and user docs in the same pass.
