using Xunit;

// Serialize the entire Excise.App.Tests assembly — DO NOT re-enable parallelism.
//
// The headless GUI tests render with REAL Skia (TestAppBuilder sets
// UseHeadlessDrawing=false). SkiaSharp's font subsystem reaches a *process-wide*
// native font manager that corrupts/crashes the host when multiple managed
// threads create typefaces / measure text concurrently (see the
// `FontManagerLock` note in Excise.Rendering — the per-renderer lock only guards
// typeface *acquisition*, not every native font path). Under xunit's default
// 4-way collection parallelism this was the root cause of the chronic #363
// "Test host process crashed" failures (blame blank; ~640 tests then a native
// death in ~18s).
//
// What serializing guarantees: no two TESTS run at once. What it does not: a
// single test still puts work on the thread pool (Task.Run, ConfigureAwait(false)
// continuations, the thumbnail service, viewer band renders), so Skia is still
// reached from several threads inside one test. Code that hands an SKBitmap
// across threads must own its lifetime itself; this attribute does not (#1517:
// a disposed SKBitmap read by SKBitmap.Copy on a ".NET TP Worker" faults in
// sk_bitmap_get_info at 0x18, a null handle).
//
// NOTE: a xunit.runner.json previously tried to set this but was never copied to
// the output directory, so it had no effect. This compiled-in attribute is the
// authoritative setting (mirrors Excise.Cli.Tests, which serialized for an
// analogous reason).
[assembly: CollectionBehavior(DisableTestParallelization = true)]
