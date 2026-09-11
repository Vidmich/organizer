---
id: 12
title: Drag & drop reorder and move
status: todo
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
