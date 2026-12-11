---
name: organizer-work-on-items
description: Keep Organizer in sync while working on its issues, tasks or milestones. Look the item up first, mark it in progress, record what was done and what is left in its body, then resolve it, and create items for new work found on the way. Use whenever work starts on, finishes or changes the scope of an Organizer item.
---

# Working on Organizer items

Organizer holds the plan. Keep it current while you work, so the user sees progress in the app and the next session knows where things stand.

## Before starting

1. Find the item: `search` (words, or `#12` for a number), or `get_issue` / `get_task` / `get_milestone` with project, list and id.
2. Treat it as the source of truth together with any local task file. If the two disagree, point out the difference and ask which one is right; do not overwrite either.
3. Say the item's name and a one-line summary of what it asks before doing the work.
4. Mark it started: `set_issue_status` with `in-progress` for an issue. Tasks and milestones have no in-progress state; leave `done` false.

## While working

- Scope changes: update the body with `update_issue`, `update_task` or `update_milestone`. Keep the original request text and add below it.
- New work found on the way: create it where it belongs (`create_issue`, `create_task` with `milestone` when it is part of one, `create_milestone`) instead of quietly widening the current item.

## When done

1. Add a `## Resolution` section to the body: what was done (with commit ids if there are any), the decisions made, and what is left to check by hand. A body update replaces the whole body, so send the original text plus the new section.
2. Close it: `set_issue_status` with `resolved` (or `closed` when dropped, with the reason in the body); `update_task` or `update_milestone` with `done: true`. A milestone with tasks is done by itself once all of its tasks are.
3. To confirm what changed, `get_issue_history` and `get_task_history` list every version.

## When Organizer cannot be reached

Carry on with the work, and list at the end which Organizer updates are still to be made.
