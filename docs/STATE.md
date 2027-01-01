# State

Version 0.7.5-dev.47 (`Directory.Build.props`); last release 0.7.4.

## What works

- Today, the board of areas and people, one window to create and edit (tasks, checklists, projects, repeats, labels, star, history), moving several at once.
- Private and household items, sharing, assignment and rotation, bin with undo, reminders at their time.
- Capture in one line, AI proposals and tidying, Google Tasks both ways, the door for Calendar.

## Open

- Base fault: a dialog card opened as a page of its own cannot be scrolled when longer than the screen (`Sheet.css` gives `.sheet-body` `overscroll-behavior: contain` also in `.sheet.as-page`; `.sheet.as-page > .sheet-body { overscroll-behavior: auto }` mends it). It hits "Aufräumen" with many proposals.
- [PLAN-best-in-class.md](PLAN-best-in-class.md): the waves up to the level of Todoist and Google Tasks (parts are built; check the code before taking one).
- Search across apps: [SEARCH.md](SEARCH.md), not built, waits for base.
- On a phone a chosen filter is not shown as a chip.
- Base wishes: a `CategoryPicker` without its "choose" key for a single choice, and making a new entry inside the picker.

## Not checked

- The real Calendar against `POST /api/v1/items`, Google sync with a real account after the latest rounds, the window with a real phone keyboard.

[PLAN-daily-use.md](PLAN-daily-use.md) is built and kept because code comments cite it.
