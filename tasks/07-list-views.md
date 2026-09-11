---
id: 7
title: List views (Issues, Tasks/Milestones, Notes)
status: done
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

## Implementation notes
Done in `Organizer.App`; verified by running the app against a generated data folder (8 issues, 12 tasks incl. 2
milestones, 3 notes, and a 1 000-issue list): inline status/priority/done edits write the `.md` files, milestone
progress and overdue colouring update on toggle, an external edit of a task file shows up live, bulk actions and
context menus work, the 1 000-row list sorts in well under a second and scrolls smoothly, light and dark theme.
- `Views/ListPage` (+ `ListPageViewModel`, created per navigation with `ActivatorUtilities`, disposed in
  `OnNavigatedFrom`). One virtualised `ListView` (`SelectionMode=Extended`) for all three list types; the row template is
  chosen per row by `ListRowTemplateSelector` (`IssueRowVm`, `TaskRowVm`, `NoteRowVm`, `TaskGroupHeaderVm`), the header
  toolbar switches per `ViewModel.IsIssues/IsTasks/IsNotes`. Header: glyph, name, type badge, "N items · M shown",
  **New item** (+ **New milestone** for tasks), status chips (`CommunityToolkit.WinUI.Controls.Segmented`) or
  **Hide completed**, sort `ComboBox`, filter box (Ctrl+F). While rows are selected the toolbar row is replaced by the
  bulk bar (Status ▾ / Priority ▾ / Mark done / Mark not done / Milestone ▾ / Delete) so the list never jumps.
- Rows (`ViewModels/ItemRows.cs`): mirror the `Item`; two-way bound `ComboBox`/`CheckBox` setters call
  `ListPageViewModel.SaveRowAsync` → `SaveItemAsync`; `Refresh()` pulls the model back (guarded by `Syncing`), `Attach()`
  re-points a row when an external reload replaced the item instance. Options for the combo boxes are `StatusOption` /
  `PriorityOption` (`ListOptions`, with colour swatches); relative times via `ListOptions.Relative`.
- Tasks view is a flat list built by `BuildTaskRows`: milestones (sorted) each followed by their visible children, then a
  disabled `TaskGroupHeaderVm` row "Unscheduled" and the tasks without a (known) milestone. Milestone rows carry the
  progress bar; child rows are indented. Filter/Hide-completed keep a milestone visible while any child matches.
- View updates: `ApplyView(reset)` recomputes the desired rows; sort/filter changes replace the collection, repository
  events and inline edits go through `Reconcile` (remove / move / insert only) so scroll position and selection survive.
  The page VM subscribes to `IOrganizerRepository.Changed` itself (posted to the UI thread); `MainViewModel` no longer
  re-navigates the list page on item changes (`Concerns` → false for list nodes, rename of a list only updates the title).
- Sort/filter state per list folder is cached for the session (`ListPageViewModel.StateCache`).
- Row context menu is one shared `MenuFlyout` on the `ListViewItem` container, filled in `RowMenu_Opening` (Open, Status ▸ /
  Priority ▸ or Mark done / Set milestone ▸ / Priority ▸, Copy link, Open file, Show in Explorer, Delete); right-clicking
  a row outside the selection selects it, and the bulk commands act on the selection.
- Keyboard: Enter opens (tree selection → item page), Del deletes (confirm), Space toggles Done, Ctrl+A selects all
  (ListView), Ctrl+N creates in the current list via `MainViewModel.NewItem` → `CreateItemAsync`, which the list page also
  uses; a new item is revealed and focused in the list instead of navigating to it when the list page is showing.
- `MainWindow`: the tree's F2/Del accelerators are now scoped to the tree (`ScopeOwner`), so they don't fire while the
  list has focus; `KeyboardAcceleratorPlacementMode=Hidden` on the root removes the stray "Ctrl+N" hover tooltip.
- WinUI notes: `ListViewItem` swallows Enter, so the page uses `PreviewKeyDown`; a transparent `Grid` in a row is not
  hit-testable for right-click, so the `ContextFlyout` lives on the container style; generic types can't be `x:DataType`,
  hence the non-generic `EnumOption` hierarchy.
Hooks for later tasks:
- 08: `ListPageViewModel.Open` → `MainViewModel.SelectPath(row.Path)`; the editor is reached through tree selection, so
  `INavigationService.NavigateToItem` remains the single entry point. After an editor save the list updates through the
  `ItemChanged` event (row `Refresh` + `Reconcile`).
- 11 (done): the per-row text match is now `ItemRowVm.Matches(SearchMatcher)`, so the quick filter shares the global
  search syntax; Ctrl+F reaches the filter box through `IFindTarget` (the window owns the accelerator).
- 12: `ListPageViewModel.Rows` is the display order; manual reorder should call `IOrganizerRepository.ReorderAsync` and
  the `ItemsReordered` event already re-sorts the view when the "Manual order" sort is active.
