---
id: 8
title: Item editor with Markdown preview
status: done
depends: [6]
---

# 08 — Item editor with Markdown preview

## Goal
Edit an item's metadata and Markdown body with a live rendered preview; save to disk.

## Scope (Organizer.App)

### Layout (`ItemPage`)
- Top: editable Title (`TextBox`, large font) and a metadata strip that depends on item type:
  - Issue: Status, Priority, Labels (token/chip input with autocomplete from existing labels in the project).
  - Task: Done checkbox, Due (`CalendarDatePicker`, clearable), Priority, Milestone (`ComboBox` of milestones in the same list).
  - Note: Tags (chip input).
  - All: created/updated (read-only), file path (click → open in Explorer).
- Body: split view — left `TextBox` (monospace, `AcceptsReturn`, tab inserts 2 spaces, Ctrl+B/I wrap selection with `**`/`_`), right rendered Markdown (`CommunityToolkit.WinUI.Controls.MarkdownTextBlock` or Markdig → WebView2 fallback if rendering is insufficient).
- Toolbar: view mode toggle **Edit | Split | Preview** (persisted per session), **Save** (Ctrl+S), **Delete**, **Open file externally**.
- Links in preview open in browser; relative links/images resolve against the item's folder.

### Behaviour
- Dirty tracking; title bar shows `*`; navigating away with unsaved changes prompts Save / Discard / Cancel.
- Autosave option: save 2 s after last keystroke (setting, default off). Explicit Save always available.
- Save → `SaveItemAsync`; title change → file rename handled by store; editor re-binds to the new path.
- Handles external change/delete per task 04 UI behaviour.
- Preview re-renders debounced (250 ms).
- Undo/redo via the `TextBox` built-in stack.

## Out of scope
WYSIWYG editing, image paste (nice-to-have backlog).

## Acceptance criteria
- Editing and saving an issue updates the file's front matter and body correctly; nothing else in the file changes.
- Preview renders headings, lists, code blocks, tables, links, task-list checkboxes.
- Closing the app with a dirty editor prompts to save.

## Depends on
06.

## Implementation notes
Done in `Organizer.App` (+ a small Core addition); verified by driving the app against a generated data folder:
editing and saving an issue rewrote only its front matter/body (canonical key order, as the store always writes),
the preview rendered headings, lists, code blocks, tables, links, images and task-list checkboxes, external edits
reloaded silently when clean and raised the Reload / Keep bar when dirty, an external delete made the editor
read-only (and it came back when the file reappeared), Save/Discard/Cancel appeared on tree navigation, Ctrl+N,
settings and window close, autosave wrote 2 s after typing, light and dark theme.
- Preview: `Organizer.Core.Markdown.MarkdownHtml` (Markdig, `UseAdvancedExtensions` + `DisableHtml`, unit-tested)
  renders the body to an HTML fragment; `Views/MarkdownPreview` shows it in a **WebView2** (no stable
  `MarkdownTextBlock` exists for WinUI 3 / Windows App SDK 2.x, only a Labs preview). One WebView2 is shared by all
  item pages and re-parented (creating one per navigation is slow and memory-hungry); the shell page with the CSS
  is loaded once and the fragment is pushed as a web message, so scrolling survives re-renders. The item's list folder
  is mapped to the virtual host `preview.organizer` (`SetVirtualHostNameToFolderMapping`) so relative links and images
  resolve; every click is intercepted in script and routed: `organizer://` → tree selection, `http(s)`/`mailto` →
  `ShellLauncher.OpenUrl`, relative → the file next to the item. The browser profile lives in
  `%LOCALAPPDATA%\Organizer\WebView2` (`WEBVIEW2_USER_DATA_FOLDER`, set in `App`).
- `Views/ItemPage` + `ItemPageViewModel` (created per navigation with `ActivatorUtilities`, disposed in
  `OnNavigatedFrom`): title box, type-specific metadata strip (issue: status, priority, labels; task: done, milestone
  flag, due `CalendarDatePicker` with clear button, priority, milestone `ComboBox` of the list's milestones; all: tags,
  created/updated, file name → Show in Explorer), toolbar (Edit | Split | Preview `Segmented`, remembered for the
  session; Save Ctrl+S; Open file; Delete; ⋯ Copy link / Show in Explorer / Autosave). Labels and tags use
  `CommunityToolkit.WinUI.Controls.TokenizingTextBox` with suggestions from the same project (`SuggestLabels`/`SuggestTags`).
- Body editor is a plain `TextBox` (monospace, wrap): Tab inserts two spaces or indents a multi-line selection,
  Ctrl+B / Ctrl+I wrap or unwrap the selection (`SelectedText` edits stay in the built-in undo stack), Enter in the title
  moves to the body. The TextBox delivers `\r` line breaks; the view model normalises to `\n` for comparison and save.
- Dirty tracking compares every field with the model (`ComputeDirty`); the window caption becomes `Title* — Organizer`
  (`MainViewModel.WindowTitle`, also `Window.Title`). Preview re-renders 250 ms after the last keystroke on a worker
  thread; autosave (`AppSettings.Autosave`, default off, new in Core with JSON round-trip test) saves 2 s after the last
  change and is toggled from the ⋯ menu (task 09 adds it to the settings page).
- Navigation guard: `INavigationGuard` (`ConfirmLeaveAsync`, `IsShowing`) on the page, `INavigationService.ConfirmLeaveAsync`
  / `IsCurrent`. `MainViewModel.NavigateAsync` asks before leaving a dirty editor and puts the tree selection back on
  Cancel; the same check runs for Open (Enter / click on a node), Ctrl+, settings, Move to ▸ of the open item, and the
  window's Closing handler. `IsShowing` compares list folder + id, so a reloaded instance (F5, external change) never
  counts as a new target; rebuilds of the tree suppress navigation while the TreeView drops its selection.
- Changes from elsewhere (`IOrganizerRepository.Changed`, posted to the UI thread): own save is ignored; an in-app change
  by someone else (tree rename, list page, later MCP) or an external `ItemChanged` reloads silently when clean, otherwise
  shows the InfoBar with **Reload** (rebinds to the new instance) / **Keep my version** (next save overwrites; the store
  lets the stale instance take the file over). `Reset`/`StructureChanged` resolve the item again by project/list name and
  id; identical content is rebound quietly. `ItemRemoved`/`ItemMoved` make the editor read-only with an InfoBar; an
  external delete keeps the page on screen (`MainViewModel.RemoveNode(keepPage)`), an `ItemAdded` with the same folder and
  id revives it. List/project renames refresh breadcrumb, link and path.
- Focus: Enter / double-click / click on a node (`MainViewModel.RequestContentFocus`) puts the caret into the body;
  arrow-key navigation in the tree keeps its focus. Tree fixes made on the way: the TreeView's stale-node removal after
  a rebuild no longer clears the view-model selection, and expansion is re-applied after a rebuild (recycled containers
  push `IsExpanded = false` through the two-way binding).
- `IDialogService.AskSaveAsync` (Save / Don't save / Cancel), `ShellLauncher.OpenUrl`, `MainViewModel.DeleteItemAsync`.
Hooks for later tasks:
- 09: settings page gets an **Autosave** toggle bound to `AppSettings.Autosave`; the editor follows `ISettingsService.Changed`.
- 10: MCP edits arrive as non-external `ItemChanged` on the same instance; the editor treats them like a tree rename
  (silent reload when clean, Reload / Keep bar when dirty).
- 11: `organizer://Project/List/Id` links in previews resolve through `ItemPageViewModel.OpenOrganizerLink` → `MainViewModel.SelectPath`.
- 13 (done): hiding to the tray does not call `INavigationService.ConfirmLeaveAsync`; Exit does (showing the window
  first when `HasUnsavedChanges`).
