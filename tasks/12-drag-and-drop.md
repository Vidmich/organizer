---
id: 12
title: Drag & drop reorder and move
status: done
depends: [6, 7]
---

# 12 — Drag & drop reorder and move

## Goal
Reorder items within a list and move items/lists between parents using drag & drop, persisting the result to disk.

## Scope (Organizer.App + Core)

### Items
- Drag an item row in a list view or an item node in the tree.
- Drop **within the same list** → reorder: `ReorderAsync` rewrites `order` in the front matter of affected items only (renumber 10, 20, 30… to leave gaps and minimize file writes).
- Drop **on another list node** (same or different project) → `MoveItemAsync` (new id in target). Confirm dialog when the target list is a different type ("Convert issue to task?").
- Tasks view: drop a task onto a milestone header → sets `parent`; drop onto "Unscheduled" → clears `parent`.
- Multi-select drag supported in list views.

### Lists
- Drag a list node onto another project → move folder (`Directory.Move`), ids unchanged. Reorder lists within a project → `order` in `_list.md`.

### Projects
- Not draggable in v1 (alphabetical).

### UX
- `CanDrag`, `AllowDrop` on `TreeView`/`ListView`; `DragOver` sets `AcceptedOperation` Move and caption "Move to {list}" / "Reorder"; invalid targets (e.g. item onto project node, list onto `No project` is valid, list onto list is invalid) show None.
- Escape cancels. Undo (Ctrl+Z) for the last move/reorder (single-level, in-memory reverse op).

## Out of scope
Drag from/to Explorer (external files), cross-app drag.

## Acceptance criteria
- Reordering three items and restarting the app preserves the order.
- Moving an item to another project produces the file in the new folder with a new sequential id and removes the old file.
- Dropping a task on a milestone updates the milestone's progress bar immediately.

## Depends on
06, 07.

## Implementation notes
Done in Core (`ManualOrder`, list move/reorder in the store and repository) and the app (tree + list page drag & drop,
undo). Verified by 11 new Core tests and live on a scratch data folder: reordering issues in the list view wrote the
moved file only (`order: 15` into a 10/20 gap) and the order survived a restart; a task dropped on a milestone row
moved under it and the progress bar went 2/4 → 2/5 immediately; a drop between another milestone's children set the
milestone and the position; a drop on "Unscheduled" cleared the milestone; a three-row multi-select drag; a list row
dropped on the tree's Issues node asked "Convert 'Call the dentist' to an issue?" and produced `Issues/0011-…` with the
task file gone; a list node dropped on "No project" moved the folder (ids unchanged) and reordering lists by dropping
one on a sibling wrote the changed `_list.md` files; every operation was reverted with Ctrl+Z; Escape cancelled a drag.
- `ManualOrder.Assign(current)` computes new `order` values for an arranged sequence: the longest increasing run of
  existing values is kept, the others go into the gaps (midpoints) and, when a gap is too small, the rest is renumbered
  in steps of 10. `ReorderAsync` / `ReorderListsAsync` write only the entries whose value changed; new items and lists
  are created 10 apart (`ManualOrder.Next`). Existing data with 0, 1, 2… gets renumbered on its first reorder.
- Store/repository: `MoveListAsync(list, project)` (`Directory.Move`, `ItemList.Project` re-pointed, paths rebased,
  appended to the target's order, `_list.md` rewritten with description/extra fields kept) and
  `ReorderListsAsync(project, order)`. Events `ListMoved` (`Project` = new, `PreviousProject`) and `ListsReordered`.
- `DragPayload` (static `Current`) carries the dragged items or list for the duration of a drag; nothing is serialised
  into the data package. `DropPlan { Caption, Execute }` describes what a drop would do (`Execute` null = refused, the
  caption then gives the reason and the cursor shows "no").
- `MainViewModel.Moves.cs`: `PlanTreeDrop` (items → list node = move, items → item node = move/reorder before it,
  list → other project = move, list → sibling list = reorder before it; projects and item→project refused),
  `MoveItemsAsync` (confirm dialog when the list type differs, editor dirty check), `DropItemsAsync`, `DropListAsync`,
  `DropListBeforeAsync`, `Arrange` (re-inserts a block before/after an anchor, anchors inside the selection are skipped
  over), and the single-level undo: `RecordUndo(description, revert)` / `UndoCommand` (Ctrl+Z outside text boxes; cleared
  on `Reset`). Undo of a cross-list move moves the (again new) instances back and restores the source order. The
  context menu "Move to ▸" now goes through `DropItemsAsync` too, so it also confirms conversions and can be undone.
- List page (`ListPageViewModel.PlanDrop` / `DropAsync`, `RowDrop`): the page hit-tests the realized containers; the
  middle half of a milestone row and the whole "Unscheduled" header are "into" targets, anything else an insertion
  point shown as a 2 px accent line (a frame for "into"). Between rows: reorder when the sort is "Manual order"
  (otherwise refused with "Sort by 'Manual order' to reorder"), plus in task lists the milestone of the group the
  insertion point falls into (the row below, else the row above). Rows from another list are moved here first
  (same confirmations) and then placed. Multi-select: dragging a selected row takes the selection along.
- Tree (`MainWindow`): `CanDragItems` on, `CanReorderItems` off; projects cancel the drag. Drag events over a row are
  raised on the `TreeViewItem` and never reach the TreeView (only those over the gaps between rows do), so each
  container hooks `DragOver`/`Drop` in `Loaded` with `handledEventsToo`; the hovered node is found by position among
  the realized containers. Tree-sourced drops are accepted as `Link`, not `Move`: `TreeViewItem.OnDrop` re-parents the
  dragged node inside the bound collections whenever a tree drag ends with Move, even with `CanReorderItems` off.
- WinUI's TreeView ignores `ObservableCollection.Move` and drops its selection when the selected row (or a row near a
  drop) is removed, so `Resort`/`SortAll` now re-insert nodes (`MoveSibling`) and `Tree_SelectionChanged` restores a
  selection the view lost while the view model's node is still attached (`IsAttached`). `ListMoved` recreates the list
  node under the new project keeping expansion and selection without re-navigating.
Hooks for later tasks:
- 13 (done): undo is in-memory only and survives hiding to the tray; `ClearUndo()` runs on `Reset`.
- 15: `ManualOrderTests`, `FileOrganizerStoreTests.MoveList_*` / `ReorderLists_*`, `OrganizerRepositoryTests.List_move_and_reorder_*`.
- 16: MCP has no move/reorder tools yet; `IOrganizerRepository.MoveItemAsync/ReorderAsync/MoveListAsync` are ready for them.
