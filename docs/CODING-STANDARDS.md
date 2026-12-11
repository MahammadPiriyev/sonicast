# C# / .NET engineering standards

- Nullable reference types enabled; treat warnings as errors in CI (`-warnaserror`).
- File-scoped namespaces; one public type per file; `_camelCase` private fields; `Async` suffix for async methods (see `.editorconfig`).
- `Sonicast.Core` has no UI dependencies. UI code never runs on, or blocks, audio threads.
- **Audio threads:** no allocations, no blocking locks, no LINQ, no logging I/O, no exceptions for control flow. Preallocate buffers; use lock-free SPSC ring buffers and `Volatile`/`Interlocked`.
- Dispose every `IDisposable` and COM object deterministically; document ownership on fields. Unsubscribe events on dispose.
- One output pipeline's failure must never stop other pipelines or the capture.
- Never route audio to the endpoint being captured (feedback prevention).
- New NuGet packages require maintainer approval and an entry in `docs/DECISIONS.md`.
- Comments explain *why*, not *what*. Public APIs get XML doc comments.
- Tests: xUnit, deterministic, fakes over real devices; real-device tests use `[Trait("Category", "Hardware")]`.
