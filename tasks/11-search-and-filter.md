---
id: 11
title: Global search and filtering
status: todo
depends: [3, 6]
---

# 11 — Global search and filtering

## Goal
Find any item across all projects by text, and filter list views by metadata.

## Scope

### Core (`Organizer.Core`)
- `ISearchService { IReadOnlyList<SearchHit> Search(SearchQuery q); }` over the in-memory repository (no external index in v1).
  - Task 10 shipped a stop-gap `Organizer.Mcp.Tools.SimpleSearch` (AND over title/labels/tags/body, `#id`, title >
    labels > body ranking, 60-char snippet radius) behind the `search` tool; replace it with this service.
- `SearchQuery { string Text; string? Project; ListType? Type; IssueStatus? Status; bool? Done; Priority? Priority; string? Label; int Limit = 50; }`
- Matching: case-insensitive, all terms must match (AND) across title, body, labels/tags; `#12` matches id; supports simple prefixes: `project:foo`, `type:issues`, `status:open`, `label:ui`, `is:done`, `is:open`.
- Ranking: title match > label match > body match; then updated desc.
- `SearchHit { Item Item; string Snippet (±60 chars around first match); double Score; }`
- Index rebuilt incrementally on repository `Changed` events.

### App
- Search box in the title bar (Ctrl+F / Ctrl+K focuses it), `AutoSuggestBox` with live results (debounced 200 ms): icon, project › list, title, snippet.
- Enter / click → selects the item in the tree and opens it.
- **Search results page** for full result list when pressing Enter with >1 results; results grouped by project.
- Per-list quick filter (task 07) reuses the same matcher on the current list only.

## Out of scope
Fuzzy/full-text engines (Lucene), regex.

## Acceptance criteria
- Typing part of a word in the body of an item in another project surfaces it in the suggestions.
- `status:open type:issues crash` returns only open issues containing "crash".
- Search over 5 000 items responds in < 100 ms.
- Unit tests (15) for parsing prefixes and ranking.

## Depends on
03, 06.
