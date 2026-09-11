---
id: 11
title: Global search and filtering
status: done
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

## Implementation notes
Done in `Organizer.Core.Search` (query, matcher, service), wired into the app (title-bar box, results page, list
quick filter) and the MCP `search` tool. Verified by 38 new Core tests (parsing, matching, ranking, snippets, filters,
index maintenance, 5 000-item timing) and live against the running app on a scratch data folder: typing `quok` in the
title bar surfaced a note of another project by a body fragment; Enter with one hit opened it and selected it in the
tree; `crash` showed the ranked suggestions and Enter opened the results page grouped by project; clicking a result
opened it; `status:in-progress type:issues crash` narrowed to one issue, `type:issues label:bug` (filters only)
listed the three bug issues; an external file edit made a new hit appear on the results page without a refresh;
Ctrl+F on a list page went to that list's filter (`label:ui is:open` → 1 of 10 shown), Ctrl+F elsewhere and Ctrl+K
went to the title-bar box; Escape cleared it and returned the focus to the tree; no-hit queries show "Nothing found".
- `SearchQuery` (record): `Text`, `Project`, `Type`, `Status`, `Done`, `Priority`, `Label`, `Limit = 50` (≤ 0 = no
  limit). `Parse` understands `project:`, `type:`, `status:`, `priority:`, `label:`/`tag:`, `is:open|done|closed`,
  double quotes for values and phrases; a prefix with an unknown value stays text; later prefixes win; `ToString`
  round-trips. `Terms` splits `Text` (quotes group words).
- `SearchMatcher` applies one query to items: filters first (`Done` maps to task `Done` / issue `IsClosed`, notes are
  excluded by it; `Status` implies issues; `Priority` issues + tasks; `Label` = whole label or tag, case-insensitive;
  `Project` by name), then every term must occur in title, labels/tags or body (`OrdinalIgnoreCase` substring; `#12`
  = id). Score per term: id 5, title 3 (+0.5 when the title starts with it), label 2, body 1; ties by `Updated` desc.
  `SearchHit { Item, Snippet, Field, Score }`: the snippet is ±60 chars around the first body match, else the start
  of the body (max 120 chars), whitespace collapsed and Markdown heading markers dropped; empty for an empty body.
  `Field` (id/title/label/body/none) says where the best match was.
- `SearchService(IOrganizerRepository)` keeps a dictionary of attached items (plus their label/tag strings) and
  follows `Changed`: item events touch one entry (`PreviousItem` instances are dropped), list/project removal drops the
  subtree, `Reset`/`StructureChanged` rebuild; renames need nothing because names are read from the model at query
  time. Reads copy the entry array under a lock and scan outside it, so MCP threads and the UI can search
  concurrently. 5 000 items with two terms and no limit: ~16 ms in Debug (the test asserts < 100 ms).
- App: `IWorkspaceService.Search` creates the service next to the repository (disposed with it); `SearchViewModel`
  drives the title-bar `AutoSuggestBox` (200 ms debounce, 8 suggestions, search on a worker thread; Enter → one hit
  opens, otherwise `NavigateToSearch`); `SearchResultsPage` / `SearchResultsViewModel` show up to 500 hits grouped by
  project (rank order) and re-run the query 300 ms after any repository change; `MainViewModel.OpenItem(Item)` selects
  the tree node and opens it with the focus. The box sits in the custom title bar and is registered as a
  non-client pass-through region (`InputNonClientPointerSource`) whenever its bounds change, otherwise clicks would
  start a window drag.
- Keyboard: **Ctrl+K** always focuses the global box (text selected). **Ctrl+F** focuses the open list's quick filter
  when a list page is shown (`IFindTarget`, deliberate deviation: task 07 gave Ctrl+F to the list filter and "find in
  this list" is worth its own key) and the global box otherwise. Escape in the box clears it and returns the focus
  to the tree. The tree gets the initial keyboard focus on launch.
- List quick filter: `ItemRowVm.Matches(SearchMatcher)` replaced the per-row `MatchesFilter(string)`; the filter box
  now accepts the same syntax (`label:ui is:open crash`, `#12`) and its tooltip says so.
- MCP: `search` builds a `SearchQuery` from the query text (prefixes allowed) plus the explicit `project`/`type`
  parameters and returns `{ project, list, id, title, type, snippet, field, score }`; `IRepositoryAccessor.Search`
  hands the tool the service (`FixedRepositoryAccessor` owns one for tests). `SimpleSearch` is gone.
Hooks for later tasks:
- 12 (done): nothing in search depends on order; `ItemsReordered`, `ListsReordered` and `ListMoved` are ignored by the
  index (names are read from the model at query time).
- 15: `SearchQueryTests` / `SearchServiceTests` cover the SearchService bullet of the test plan.
- 16: `OrganizerToolsTests.Search_*` exercises prefixes and filters over MCP; extend there.
