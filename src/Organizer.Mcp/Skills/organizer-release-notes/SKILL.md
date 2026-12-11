---
name: organizer-release-notes
description: Write release notes or a changelog from Organizer. Collect the issues and tasks finished since a date or in a milestone, and summarize them for users from their titles and Resolution sections. Use when asked for release notes, a changelog or a summary of finished work.
---

# Writing release notes from Organizer

## Set the range

Ask for it when the user has not said: a milestone, or everything finished since a date or the last release.

## Collect

- A milestone: `get_milestone`, then `list_tasks` with `milestone` set to its id and `done: true`.
- Since a date: `list_issues` with `status: resolved` (and `status: closed` for issues that were dropped, which usually stay out of the notes), keeping those whose `updated` time is after the date.
- Read each item with `get_issue` or `get_task`. Its `## Resolution` section says what was actually done; the title alone can mislead.
- When it matters when something changed, `get_issue_history` and `get_task_history` list every version with its time.

## Write

- Group the entries: **New** (label feature), **Improved**, **Fixed** (label bug).
- One line per entry, written for the people who use the product: what they can do now or what no longer goes wrong. Leave out internal details such as file names, refactorings and tests.
- End each line with the item's number, e.g. "(#12)".

## Afterwards

Do not change the items' status. Offer to save the notes as a note (`create_note` in a notes list of the project), and ask before doing it.
