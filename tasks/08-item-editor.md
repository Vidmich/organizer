---
id: 8
title: Item editor with Markdown preview
status: todo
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
