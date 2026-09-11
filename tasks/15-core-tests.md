---
id: 15
title: Core unit tests
status: done
depends: [2, 3, 4, 5, 11]
---

# 15 — Core unit tests

## Goal
Automated xUnit coverage for everything in `Organizer.Core` that is not UI. Written alongside tasks 02–05 and 11, not after.

## Scope (`tests/Organizer.Core.Tests`)

### Fixtures
- `TempDataFolder : IDisposable` — creates a unique temp root, deletes it on dispose.
- `Samples/` — hand-written .md files: full issue, task with milestone, note, file without front matter, file with unknown keys, file with CRLF, file with id/filename mismatch.

### Test areas
- **FrontMatterSerializer** — parse/write round trip byte-for-byte for every sample; missing front matter; malformed YAML → `FormatException` with line number; unknown keys preserved.
- **ItemMapper** — every field for each type; enum parsing is case-insensitive; invalid enum value → default + warning.
- **SlugHelper** — unicode → ASCII, length cap, invalid Windows chars, reserved names (`CON`, `NUL`).
- **FileOrganizerStore**
  - `LoadAllAsync` creates root and `No project`.
  - Create/rename/delete project, list, item; `No project` protections.
  - Sequential ids: 100 parallel `CreateItemAsync` → ids 1..100 unique; `_list.md` missing → id inferred.
  - Rename item → file renamed, id kept.
  - Move item between lists (same type, cross type conversion rules).
  - Reorder writes only changed files (check `LastWriteTime`).
  - Atomic write: no `.tmp` left behind.
  - `PathGuard` rejects `..`, absolute, invalid chars.
- **DataFolderWatcher** — external create/modify/delete raises the right event once (debounce); self-writes suppressed; `.tmp` ignored. Use real `FileSystemWatcher` with generous timeouts (≤ 2 s) and mark as `[Trait("Category","Integration")]`.
- **SettingsService** — defaults, round trip, corrupt file → defaults + `.bak`, validation of port/path, `Changed` event carries property names.
- **SearchService** — prefix parsing (`status:`, `type:`, `is:`, `#id`), AND semantics, ranking order, snippet extraction, incremental index update after `Changed`.

## Acceptance criteria
- `dotnet test tests/Organizer.Core.Tests` green on Windows; runs in < 30 s.
- Line coverage of `Organizer.Core` ≥ 80 % (coverlet, reported in CI).

## Depends on
02, 03, 04, 05, 11 (tests are added as each lands).

## Implementation notes
The suite had been written alongside tasks 02–11 (367 tests); this task closed the gaps against the checklist above
and added coverage measurement. 392 tests, about 4 s.
- New `AtomicFileTests`: UTF-8 without BOM, no `.tmp` left after success/failure/cancellation, old content kept
  when the target cannot be replaced (Windows throws `UnauthorizedAccessException` or `IOException` for a locked
  target; the store never relies on which).
- `FrontMatterSerializerTests`: delimiter-only files and the YAML `...` end marker; one writer test for every
  value shape the emitter supports (`.nan`/`.inf`, floats, decimals, `DateOnly`/`DateTime`/`DateTimeOffset` with
  fractions, enums, empty and nested maps, lists of maps/lists, escapes, flow-unsafe strings) with a parse-back.
- `ItemMapperTests`: invalid scalars (`id: abc`, `done: maybe`, `due: someday`, …) fall back and log one warning
  each; lenient booleans (`yes/on/1/y`); dates ↔ timestamps; typed CLR values in front matter; unknown list type
  inferred from the folder name + warning; project metadata defaults and extra keys.
- `FileOrganizerStoreTests`: corrupt `_project.md`/`_list.md` are logged and replaced by defaults/inferred
  metadata; `RenameList` no-op/duplicate cases; `SaveItem` refuses to rename over a foreign file and leaves both
  files untouched.
- The 5000-item search timing test allows 1 s instead of 100 ms when coverlet has instrumented the assembly
  (detected by the injected `Coverlet.Core.Instrumentation.Tracker` type); under instrumentation it exceeded
  the 100 ms budget.
- Coverage: `tests/coverage.runsettings` (coverlet collector, cobertura, `[Organizer.*]` only, source-generated
  code excluded via `GeneratedCodeAttribute`) and `scripts/Test-Coverage.ps1`, which runs `dotnet test
  Organizer.sln` with it, merges the cobertura reports of all test projects (a line hit by any test project
  counts), prints a per-assembly table, writes `coverage-summary.md` (+ `$GITHUB_STEP_SUMMARY`) and fails
  below the minimum given in `-Require` (default `Organizer.Core` ≥ 80 %). Result at the time of writing:
  Core 96.7 % lines / 82.7 % branches, Mcp 93.7 % / 63.4 % (not enforced yet, see task 16).
- `Build-Package.ps1` and the CI test step call `Test-Coverage.ps1` instead of `dotnet test` per project; CI
  uploads TRX + cobertura + summary as the `test-results` artifact.
Hooks for later tasks:
- 16: add `'Organizer.Mcp' = <min>` to the `-Require` default in `Test-Coverage.ps1` once the MCP suite is
  complete; new test projects are picked up automatically (solution-level `dotnet test`).
