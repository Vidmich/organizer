---
name: organizer-plan-milestone
description: Plan a milestone in Organizer from open issues and tasks. Agree on the goal and date, propose what belongs in it, then create the milestone and its tasks in a task list, linked to the issues they come from. Use when asked to plan a release, sprint or milestone.
---

# Planning a milestone in Organizer

## Agree on the goal

1. Ask for the goal and the target date when the user has not given them.
2. Find the task list to plan in (`list_task_lists`). Ask when the project has several.

## Gather candidates

- Issues: `list_issues` with `status: open`, then with `status: planned`.
- Tasks not yet in a milestone: `list_tasks` with `done: false`; the ones without a `parent` are unscheduled.
- Existing milestones: `list_milestones`, to avoid planning the same work twice.

## Propose before creating anything

List what you would include, each with a one-line reason and a rough size, and what you would leave out. Wait for the user's go-ahead.

## Create

1. `create_milestone` with the title, `due` (yyyy-MM-dd) and a body with the goal, the scope, and the issues it covers ("Issues #12, #15").
2. For each included issue that needs work: `create_task` with `milestone` set to the new milestone's id, an action-oriented title, and a body that names the issue it comes from ("For Issues #12").
3. Move existing unscheduled tasks in with `update_task` and `milestone`.
4. Set included issues that were planned to `open` with `set_issue_status`: they are scheduled now.

## Report

The milestone, the tasks created or moved, and what was left out and why.
