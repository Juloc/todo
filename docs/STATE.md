# State

Version 0.7.5-dev.47 (`Directory.Build.props`); last release 0.7.4.

## What works

- Today, the board of areas and people, one window to create and edit (tasks, checklists, projects, repeats, labels, star, history), marking several on the board (long press, Ctrl, Shift) with done, day, person, area, delete and Undo.
- Private and household items, sharing, assignment and rotation, bin with undo, reminders at their time.
- Capture in one line, AI proposals and tidying, Google Tasks both ways, the door for Calendar.
- A title that came from Google at a regular distance is offered as a routine (`Logic/Routines.cs`); a no is kept in `routine_no`.

## Open

- [PLAN-best-in-class.md](PLAN-best-in-class.md): the waves up to the level of Todoist and Google Tasks (parts are built; check the code before taking one).
- Search across apps: [SEARCH.md](SEARCH.md), not built, waits for base.
- On a phone a chosen filter is not shown as a chip.
- Base wishes: a `CategoryPicker` without its "choose" key for a single choice, and making a new entry inside the picker.

## Not checked

- The real Calendar against `POST /api/v1/items`, Google sync with a real account after the latest rounds, the window with a real phone keyboard.

[PLAN-daily-use.md](PLAN-daily-use.md) is built and kept because code comments cite it.
