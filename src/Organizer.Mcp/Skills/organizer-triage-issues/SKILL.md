---
name: organizer-triage-issues
description: Triage the issues of an Organizer project. Go through the new (planned) and open issues, set priority, labels and status, close duplicates, and ask the user about anything unclear instead of guessing. Use when asked to triage, groom, sort or clean up an issue list.
---

# Triaging Organizer issues

Triage decides what each issue is and how much it matters. It does not fix anything: do not start work on an issue while triaging.

## Gather

1. `list_issues` for the project (all issue lists, or the one the user named) with `status: planned`, then with `status: open`. New issues start as planned.
2. Note the labels already in use (from the results) and reuse them; add a new label only when none fits.
3. Read an issue with `get_issue` when its title is not enough to judge it.

## Decide, issue by issue

- **Priority** (`update_issue` with `priority`):
  - `critical`: data loss, a crash, or it blocks other work.
  - `high`: an important feature broken or missing.
  - `medium`: the default.
  - `low`: polish, nice to have.
- **Labels** (`update_issue` with `labels`, which replaces them all): what kind it is (bug, feature, ...) and the area it touches.
- **Status** (`set_issue_status`): keep `planned` when it is accepted but not scheduled; `open` when it is ready to be worked on; `closed` for a duplicate or something that will not be done, with the reason added to the body.
- **Duplicates**: keep the older or more complete issue. Add "Duplicate of #N" to the other one's body and close it.
- **Unclear issues**: do not guess. Collect the questions and ask the user, one question at a time.

## Report

Finish with a short table: number, title, priority, labels, and the status change, followed by the open questions.
