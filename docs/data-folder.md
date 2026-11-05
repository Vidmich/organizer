# Organizer data folder

Everything Organizer knows lives in one folder of plain files (default: `Documents\Organizer`; change it in
Settings ▸ Data). The folder tree mirrors the tree in the app, so it can be browsed, edited, versioned and
synced with any tool. The app watches the folder and picks up outside changes while it runs.

## Layout

```
<data folder>/
  .organizer.json             the list of projects, which of them are archived (and since when)
  No project/                 default project, always present
    _project.md               optional: description, created
    Issues/
      _list.md                front matter: type: issues, nextId: 13, created
      0001-login-fails.md
      0012-crash-on-start.md
    Tasks/
      _list.md                type: tasks
      .history/               the versions of the list's items, one file per item (issues and tasks)
        0002.jsonl
      0001-release-1-0.md     milestone
      0002-write-docs.md      parent: 1
    Notes/
      _list.md                type: notes
      0001-meeting-2026-09-11.md
      Recipes/                a folder: a sub-directory of a notes list
        _folder.md            optional: description, created
        0002-soup.md          ids stay unique per list, whatever folder the note is in
        Sweet/                folders nest to any depth
          0003-pancakes.md
  My other project/
    ...
```

- A **project** is a folder directly under the data folder that `.organizer.json` names; the folder name is
  the project name. A folder copied in by hand is ignored until a project of that name is created in the app,
  which then takes the folder over with what it holds (and gives it a `_project.md`).
- `.organizer.json` lists the projects, active or **archived** (with `archivedAt`). A start loads only the
  active ones; archived projects are listed under "Archived Projects" at the bottom of the tree without being
  read, and are hidden from the search and the MCP server until they are unarchived. Their folders stay where
  they are. When the file is missing it is rebuilt from the folders that hold a `_project.md` (all active); an
  unreadable one is kept as `.organizer.json.bak` and rebuilt the same way. Projects whose folder is gone are
  dropped from it. The default project cannot be archived.
- A **list** is a folder inside a project. Its `_list.md` says which kind it is (`issues`, `tasks` or `notes`)
  and holds the next item id. A project may have several lists of the same kind. Without `_list.md` the kind
  is inferred from the folder name (`Issues`, `Tasks`, `Notes`; anything else is notes).
- An **item** is one Markdown file `NNNN-slug.md` in a list folder: the id (4+ digits) and a slug made from
  the title. The id in the front matter is authoritative; the file is renamed when the title changes.
- A **folder** is a sub-directory of a notes list (any depth), like a file-system folder: it holds note
  files and other folders. The directory name is the folder name; an optional `_folder.md` carries a
  description (its body) and `created`. Note ids stay unique per list, so a note keeps its id and its
  `organizer://` link when it moves between folders. Sub-directories of issue and task lists are ignored.
- Folders whose name starts with `.` and files that are not `NNNN-….md` (or that start with `_`) are ignored,
  so attachments and images can live next to the items and be linked from their bodies with relative links
  (`![sketch](sketch.png)`).
- Each project folder gets a `.index.json`: a cache of the project's items and metadata with the last-write
  time and length of each file. Starting the app reads that one file per project and only the item files
  that changed since (by time or length); the index is rewritten after such a start. It is safe to delete
  (the next start reads every file and writes a new one) and never authoritative: the Markdown files are.
- Issue and task lists keep the **history** of their items in `.history/NNNN.jsonl`, one JSON object per
  line, oldest first. Each line is one version: when (`at`), by whom (`source`: `app`, `mcp`, `outside` for a
  file edited outside Organizer, `unknown` for the version an item had when history began), what happened
  (`kind`: `created`, `edited`, `moved`, `restored`, `recorded`), the fields that changed (`changes`, each
  with `field`, `from`, `to`), whether the body changed (`body`) and the whole item file of that version
  (`text`). Saves of one item from one source within two minutes are one entry (autosave while typing). The
  history moves and is deleted with its item and is never read at startup, only when an item's history page
  or the `get_issue_history` / `get_task_history` tools ask for it. Deleting a `.history` folder loses the
  history and nothing else. Notes keep no history.

## Item file

```markdown
---
id: 12
title: Crash on start
status: planned         # issues: planned (new issues), open, in-progress, resolved, closed, archived (put away: not in the tree); missing = open
priority: high          # issues and tasks: low, medium, high, critical
labels: [ui, urgent]    # issues
done: false             # tasks
due: 2026-10-01         # tasks, optional
parent: 1               # tasks, optional: id of the milestone in the same list
milestone: true         # tasks, optional
tags: []
order: 3
created: 2026-09-11T10:15:00+02:00
updated: 2026-09-11T10:20:00+02:00
---

Markdown body. GitHub-style extras (tables, task lists, strikethrough, footnotes) are rendered in the preview.
```

Unknown front-matter keys are kept when Organizer saves the file. Line endings are preserved. An item file
without `created` / `updated` (written by hand) shows the file's own creation and last-write times until it is
saved, which writes them.

When editing by hand, quote a value that contains `: ` or ` #` (`title: "Release: the last steps"`);
Organizer writes such values quoted. A top-level value left unquoted that breaks the YAML is still read
as the text written there (with a warning in the log) and is quoted the next time the item is saved.
Other front-matter errors make the file unreadable: a new file is left out, an item whose file breaks while
the app runs keeps its last good version. The status bar then shows "N files could not be read"; the link lists
the files with the error and opens the first one in an editor. Fixed files are picked up as soon as they are saved.

## Links

`organizer://Project/List/12` addresses an item (copy it from the editor's ⋯ menu); such links in an item body
select that item when clicked in the preview. `http(s)` and `mailto` links open in the default browser or mail
client, relative links open the file next to the item.

## Settings and logs

`%LOCALAPPDATA%\Organizer\settings.json` holds the app settings (theme, data folder, MCP server, startup);
`%LOCALAPPDATA%\Organizer\logs` the log files. Neither is part of the data folder.

The logs folder also holds a `running` marker while the app is up. When a start finds it, the previous run
ended without an orderly exit (a crash, a kill, a shutdown); the log then gets a warning and, if Windows
recorded an "Application Error" event for Organizer.exe since that run began, its faulting module and
exception code. Memory figures are logged at start, every 30 minutes, with every unhandled exception and
at exit, so a leak shows as a trend.
