# Dates shared by To-Do and Calendar (todo's view, 2026-12-11)

To-Do and Calendar are one focus pair. This page is To-Do's proposal for how the two share dates; Calendar's chat writes its view beside it, and the owner decides. Section 9 of [ARCHITECTURE.md](ARCHITECTURE.md) describes what is built: the door `plannable` and `progress`, with the planned slot and `undone` (22 December).

## The proposal: each date has one owner

| Date | Means | Owned by | The other app |
|---|---|---|---|
| **Due** (`dueOn`, optional `dueTime`) | by when it must be done | To-Do | Calendar reads it and plans before it |
| **Not before** (`notBefore`) | the earliest day it makes sense | To-Do | Calendar never plans earlier |
| **Planned** (a slot, e.g. Thu 14:00 to 15:00) | when the person will do it | Calendar | To-Do shows it as a chip "im Kalender: Do. 14:00", read-only |
| **Done** (a completion) | when it was done | whoever ticks first | the other app hears it (`progress done`, or the cursor of `plannable`) |

- One source per date, so the two apps never fight over a value and nothing is copied back and forth.
- A to-do with a time ("Klempner anrufen Freitag 18 Uhr") stays a to-do: Calendar shows it as a task at that time, not as an event of its own. Changing the time happens in To-Do (Calendar's click opens the item in To-Do's window).
- An appointment ("Zahnarzt Do 10:00") belongs in Calendar, not in To-Do. The capture line of To-Do keeps working for tasks only; it does not create events.

## What it needs

- **Built (22 December, agreed with the Calendar chat):** Calendar sends the planned slot with `progress planned` (`{sub, state: "planned", start, end}`); To-Do keeps one slot per item, occurrence and person (`plan_slot`) and shows "im Kalender" with the day and time on the rows of Heute, Eingang, Demnächst and Alle, as a fact on the item and in `read_item`, for the person whose slot it is. The same span again is `changed: false`. A new due date, a done or dropped item and the bin clear the slot. Calendar can take its own tick back with `progress undone`.
- Calendar shows To-Do's items by `dueOn`/`dueTime` from `plannable` and opens `/items/{id}` of To-Do on a click.
- A task that becomes a project is no longer planned itself, only through its steps: the next read since a cursor lists the item with the state `waiting`, so Calendar stops planning it (the same word as a step that is not the next one; anything but `open` means stop).

## Other ways (for the owner's choice)

1. **This proposal**: To-Do owns due dates, Calendar owns planned slots; each shows the other's read-only.
2. **A to-do with a time becomes a calendar event** (Calendar owns the time once one is set). Simpler on the Calendar side, but the time then lives in two places and drifts.
3. **Keep them apart**: Calendar reads due dates only, To-Do never shows planned slots. Least work, but the owner sees in To-Do nothing of what he planned.
