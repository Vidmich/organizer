---
id: 2
title: Data model and Markdown file format
status: done
depends: [1]
---

# 02 — Data model and Markdown file format

## Goal
Define the in-memory domain model and the exact on-disk Markdown/YAML format, with round-trip (de)serialization.

## Scope (Organizer.Core)

### Model
- `Project { string Name; string Path; IList<ItemList> Lists; bool IsDefault }`
- `ItemList { string Name; ListType Type; string Path; Project Project; IList<Item> Items }`
- `enum ListType { Issues, Tasks, Notes }`
- `Item` (abstract) `{ int Id; string Title; string Slug; string Body; DateTimeOffset Created; DateTimeOffset Updated; int Order; IList<string> Tags; string FilePath }`
  - `Issue : Item { IssueStatus Status (Open, InProgress, Resolved, Closed); Priority Priority (Low, Medium, High, Critical); IList<string> Labels }`
  - `TaskItem : Item { bool Done; DateOnly? Due; Priority Priority; int? ParentId /* milestone */; bool IsMilestone }`
  - `Note : Item { }`
- Unknown front-matter keys must be preserved on save (store in `ExtraFields` dictionary).

### Folder layout
```
<root>/
  No project/                 # default project, always present
    _project.md               # optional: description, created
    Issues/
      _list.md                # front matter: type: issues, nextId: 13, created
      0001-login-fails.md
      0012-crash-on-start.md
    Tasks/
      _list.md                # type: tasks
      0001-release-1-0.md     # milestone
      0002-write-docs.md      # parent: 1
    Notes/
      _list.md                # type: notes
      0001-meeting-2026-09-11.md
  My other project/
    ...
```
- Project name == folder name. List name == folder name. Folder names are sanitized for Windows (`SlugHelper.ToFolderName`).
- Multiple lists of the same type per project are allowed (e.g. "Bugs" and "Feature requests", both `type: issues`).

### Item file format
```markdown
---
id: 12
title: Crash on start
status: open            # issues only
priority: high          # issues, tasks
labels: [ui, urgent]    # issues
done: false             # tasks
due: 2026-10-01         # tasks, optional
parent: 1               # tasks, optional (milestone id)
tags: []
order: 3
created: 2026-09-11T10:15:00+02:00
updated: 2026-09-11T10:20:00+02:00
---

Markdown body here.
```
- Filename: `{Id:0000}-{slug}.md`; slug = lowercase, ASCII, `-` separated, max 60 chars.
- `id` in front matter is authoritative; filename id is a mirror. On mismatch, log a warning and trust front matter.

### Serialization
- `MarkdownDocument` = `(IDictionary<string, object> FrontMatter, string Body)`.
- `FrontMatterSerializer.Parse(string)` / `.Write(MarkdownDocument)` using YamlDotNet; tolerant of missing front matter (treat whole file as body, title from first `# heading` or filename).
- `ItemMapper.ToItem(MarkdownDocument, ListType)` / `.ToDocument(Item)`.
- Line endings normalized to `\n` in memory; on write preserve the file's existing line ending style, default `\n` for new files.

## Out of scope
Actual file IO (task 03).

## Acceptance criteria
- Parsing then writing any sample file reproduces the same front matter values and body byte-for-byte for the samples in `tests/Organizer.Core.Tests/Samples/`.
- Unknown keys survive a round trip.
- A file with no front matter parses into an item with title derived from filename.

## Depends on
01.
