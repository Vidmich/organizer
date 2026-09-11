---
id: 3
title: File system storage layer
status: done
depends: [2]
---

# 03 — File system storage layer

## Goal
Implement CRUD for projects, lists and items on top of the folder layout from task 02. This is the single source of truth used by both the UI and the MCP server.

## Scope (Organizer.Core)

### Interfaces
```csharp
public interface IOrganizerStore
{
    string RootPath { get; }
    Task<IReadOnlyList<Project>> LoadAllAsync(CancellationToken ct = default);

    Task<Project> CreateProjectAsync(string name, CancellationToken ct = default);
    Task RenameProjectAsync(Project p, string newName, CancellationToken ct = default);
    Task DeleteProjectAsync(Project p, CancellationToken ct = default);

    Task<ItemList> CreateListAsync(Project p, string name, ListType type, CancellationToken ct = default);
    Task RenameListAsync(ItemList l, string newName, CancellationToken ct = default);
    Task DeleteListAsync(ItemList l, CancellationToken ct = default);

    Task<Item> CreateItemAsync(ItemList l, Item template, CancellationToken ct = default);
    Task SaveItemAsync(Item item, CancellationToken ct = default);
    Task DeleteItemAsync(Item item, CancellationToken ct = default);
    Task<Item> MoveItemAsync(Item item, ItemList target, CancellationToken ct = default);
    Task ReorderAsync(ItemList l, IReadOnlyList<Item> newOrder, CancellationToken ct = default);
}
```
- `FileOrganizerStore : IOrganizerStore` — implementation.
- `IOrganizerRepository` — in-memory cache over the store, raises `Changed` events; used by ViewModels and MCP; updated by watcher events (task 04).

### Behaviour
- On first `LoadAllAsync`: create root folder if missing; ensure `No project` folder exists (with `_project.md`, `isDefault: true`).
- `No project` cannot be renamed or deleted (throw `InvalidOperationException`).
- `_list.md` holds `type` and `nextId`; `CreateItemAsync` increments `nextId` atomically (`SemaphoreSlim` per list). If `_list.md` is missing, infer `nextId` = max existing id + 1 and infer type from the folder name (`Issues`/`Tasks`/`Notes`), default Notes.
- Rename of item title → rename file to new slug (keep id); rename list/project → rename folder.
- `MoveItemAsync` to another list: assign new id in target list, rewrite file, delete old. Cross-type moves convert fields best-effort (e.g. Issue→Task: `done = status is Resolved/Closed`).
- `DeleteProjectAsync` / `DeleteListAsync` / `DeleteItemAsync` send to the Recycle Bin (`Microsoft.VisualBasic.FileIO.FileSystem.Delete*(..., RecycleOption.SendToRecycleBin)`) rather than hard delete.
- Writes are atomic: write to `.tmp` then `File.Move(overwrite: true)`.
- `updated` timestamp set on every save; `created` set on create.
- All path operations reject names with invalid characters, `..`, or absolute paths (`PathGuard`).
- Every write records a `SelfWriteTracker` mark (path + timestamp) so the watcher (task 04) can ignore the app's own writes.

## Out of scope
Watching (04), search (11).

## Acceptance criteria
- Unit tests (task 15) pass for create/rename/delete/move/reorder using a temp directory.
- After any operation the folder tree on disk matches the in-memory model exactly.
- Two concurrent `CreateItemAsync` calls on the same list never produce duplicate ids.

## Depends on
02.
