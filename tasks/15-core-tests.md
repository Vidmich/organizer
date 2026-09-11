---
id: 15
title: Core unit tests
status: todo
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
