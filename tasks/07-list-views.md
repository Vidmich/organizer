---
id: 7
title: List views (Issues, Tasks/Milestones, Notes)
status: todo
depends: [6]
---

# 07 — List views (Issues, Tasks/Milestones, Notes)

## Goal
When a list node is selected, show its items in a type-specific table/board on the right pane with quick inline actions.

## Scope (Organizer.App)

### Common
- `ListPage` hosting a type-specific view via `DataTemplateSelector`.
- Header: list name, type badge, item count, **New item** button, sort dropdown, quick filter box (title contains).
- Double-click / Enter opens the item editor (task 08); single click selects; Del deletes with confirmation.
- Multi-select for bulk delete / bulk status change.
- Empty state placeholder with a "Create first item" button.

### Issues view
- Columns: `#`, Title, Status (inline `ComboBox`), Priority (inline, color-coded), Labels (chips), Updated.
- Default sort: open first, then priority desc, then updated desc.
- Filter chips: All / Open / In progress / Resolved / Closed.

### Tasks / Milestones view
- Hierarchical: milestones (`IsMilestone`) as group headers with progress bar (done/total of children); ungrouped tasks under an "Unscheduled" header.
- Row: checkbox (Done, inline toggle writes file immediately), Title, Due (red if overdue and not done), Priority.
- Buttons: **New task**, **New milestone**. Context menu: **Set milestone ▸**.
- Toggle "Hide completed".

### Notes view
- Simple list/cards: Title, first 120 chars of body as preview, Tags, Updated desc.

### Behaviour
- Inline edits (status, priority, done) call `SaveItemAsync` directly; no need to open the editor.
- View reacts to repository `Changed` events (external edits appear live).

## Out of scope
Editor content, global search across lists (11), drag & drop (12).

## Acceptance criteria
- Each list type renders its dedicated view and inline edits persist to the .md file.
- Overdue tasks are visibly highlighted; milestone progress updates when a child is checked.
- 1 000 items in one list render and scroll smoothly (virtualized `ListView`/`ItemsRepeater`).

## Depends on
06.
