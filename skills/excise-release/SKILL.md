---
name: excise-release
description: Plan and ship an Excise release with one package build and the smallest test run that can still catch a user-visible regression. Use for release readiness, tagging, packaging, publishing, or installing Excise releases.
---

# Excise Release

Ship once the candidate has no **major regression a typical user would notice** versus the last released version. Use the smallest trustworthy evidence that answers that question. Do not turn the repository's full validation inventory into a mandatory release checklist.

## Workflow

1. **Set the scope once.** Read `CLAUDE.md`, `docs/RELEASE_CHECKLIST.md`, and the current changelog entry. Check `git status`, candidate SHA, last release tag, and version. Identify only critical user workflows affected by the candidate. Reuse passing evidence only when it names the exact candidate commit and has a complete, trustworthy report.
2. **Ask about testing once.** Run no tests unless Marc asks. Before shipping, ask whether to do one full run (`scripts/test-all.sh`). If the answer is no, run `scripts/test-release.sh` and only the extras that match what changed. Do not add `test-all.sh`, a corpus scan, a render-quality scan, or a second rebuild of the same tree.
3. **Judge impact, not volume.** Block on reproducible crashes, hangs, app unresponsiveness, broken core workflows, data loss/corruption, security regressions in changed behavior, version mismatch, or invalid packages. A benchmark slowdown by itself is acceptable while the app remains responsive. Corpus contract coverage, stale expectation files, reference-renderer disagreements, minor UI polish, unrelated issues, missing optional evidence, and infrastructure/telemetry defects do not block; record them once and continue.
4. **Stop investigating at the decision boundary.** For each concern ask: could resolving it change the major-regression decision? If no, stop, keep it in its existing issue or note the evidence limitation, and proceed. Do not repeatedly diagnose a host/tooling failure. Do not restart a completed or interrupted full run unless that result is necessary to answer a concrete blocker question. Do not rebuild a project that `--no-build` can already run.
5. **Build and release.** Verify version and changelog. Push the committed candidate to `develop`. Create and push an annotated `vX.Y.Z` tag. The tag is the one package build: `release.yml` builds every platform, checks Native AOT and checksums, and opens a draft. Do not start a `workflow_dispatch` dry run first. Inspect the draft assets and checksums, fast-forward `main` to the tag, and publish the draft release. Follow existing authorization boundaries for external writes and installations; a skill does not itself grant permission.
6. **Install only when requested.** Verify the downloaded platform asset against its published checksum, preserve the current installation recoverably, install, and confirm the reported version and successful launch. Do not interrupt foreground user work without authorization.

## Release tests

```bash
scripts/test-release.sh
```

That builds `excise.sln` once, then runs the fast set without `RenderingContractCoverageTests`, then Rendering `Kind=Unit`, then Copy `Kind=Unit`. Add extras only when the release changed that area:

| Change | Extra |
|---|---|
| App, viewer, or print UI | `--app` |
| Print path | `--print`, and never in the same run as `--app` |
| Encryption writer or owner-password open | `--encryption` |

Do not run App tests and print tests together. Do not run `test-all.sh` unless Marc asked for that full run.

## Excise-specific boundaries

- Read `docs/RELEASE_CHECKLIST.md` for exact tag, workflow, asset, and `main` mechanics; this skill narrows test selection, package builds, and stop conditions.
- Do not edit product code merely to make unrelated gates green during release. If a new code change is proposed as a blocker, explain the reproducible major user impact and let the user review that change before treating it as required.
- PDFium is a reference renderer in a child process, and `test-pdfs/pdfium/` is Chrome's test corpus. Neither is Excise's engine. A missing or stale contract for a corpus PDF is not a release blocker.
- Report what passed, what remains unverified, and whether any limitation changes the release decision. Never describe interrupted or incomplete evidence as a pass.
