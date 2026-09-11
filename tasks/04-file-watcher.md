---
id: 4
title: File system watcher and live refresh
status: todo
depends: [3]
---

# 04 — File system watcher and live refresh

## Goal
Detect external changes to the data folder (editor, git, MCP client, sync tool) and update the in-memory repository and UI without a manual refresh.

## Scope (Organizer.Core + App)
- `DataFolderWatcher : IDisposable` wrapping `FileSystemWatcher` (recursive, filter `*.md` plus directory events, `NotifyFilters.FileName | DirectoryName | LastWrite`).
- Debounce events (300 ms) and coalesce per path; ignore `.tmp` files and paths recorded by `SelfWriteTracker` within the last 2 s.
- Map events to repository operations:
  - item file created/changed → re-parse that file, replace item, raise `ItemChanged`.
  - item file deleted → remove item, raise `ItemRemoved`.
  - folder created/deleted/renamed → reload that project/list subtree, raise `StructureChanged`.
  - `_list.md` / `_project.md` changed → reload metadata.
- On watcher error (buffer overflow) → full reload.
- Restart watcher when the data path setting changes (task 05).
- Also keep a manual **Refresh (F5)** command that does a full reload.

### UI behaviour (App)
- Tree updates in place; selection preserved when possible.
- If the currently open item changes on disk while the editor is **clean** → reload silently.
- If it changes while the editor is **dirty** → show an InfoBar: "This item was changed on disk. [Reload] [Keep my version]". Keep = next save overwrites.
- If the open item is deleted on disk → InfoBar "Item was deleted", editor becomes read-only until closed.

## Out of scope
Merging content.

## Acceptance criteria
- Editing a file in Notepad and saving updates the tree/title within ~1 s.
- Creating a folder `NewProj/` in Explorer shows a new project in the tree.
- App's own saves do not cause a reload flicker or a "changed on disk" prompt.
- Unit tests (15) cover debounce and self-write suppression.

## Depends on
03.
