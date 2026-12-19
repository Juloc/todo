# Scope: what we build now

One page, to keep us on track. **This file says what we build and wins whenever a wish and this page disagree.** A new idea goes into `IDEAS.md`. The owner's answers are in [SCOPE-QUESTIONS.md](SCOPE-QUESTIONS.md) (two forms, 2026-11-27); the line to `calendar` was agreed with the calendar chat the same day.

Status: **agreed with the owner on 2026-11-27, re-checked with him on 2026-11-30 and 2026-12-01** (forms; the decisions are at the end). 0.2.0 and 0.2.1 were built on base 0.4.12 and released; **todo starts fresh on base 1.0** (owner, 2026-12-01). The pure rule and statistics code of 0.2.1, with its tests, is carried over; everything else is new. How it is built: [ARCHITECTURE.md](ARCHITECTURE.md).

## What the owner wants

One place for everything that has to be done, for the whole family: what is next and which steps it needs, chores that come back by themselves, lists to tick off, and the tasks the other apps produce. And to know **when and how often** something was done (cleaning the bathroom, a part of the renovation).

## What this app is

`todo` holds the things the household has to do. **Every thing is one item with options** (owner, 2026-11-30): it can come back (a chore), happen once (a task), hold other items as a checklist (packing, no order, no dates) or as a project (ordered steps; the next step is what Today shows and calendar plans). **An item belongs to the household** (every adult of it sees it) **or is private** (its person, and the people they pick). One installation is one household; only adults use it. Every completion is kept, so it can say when something was last done and how often. `calendar` gives the tasks a time: it reads the open ones from todo and reports back what it planned and what was done. Other apps (`notes`, `receipts`, `pantry`, `renovate`, `life`) deliver their tasks into todo. todo works on its own: without calendar it is a task app, and without JulOS it has its own sign-in.

## Goal

**I open todo and see what is due today for me and for the household, tick it off in one tap, and see when it was done last and how often. A big job becomes steps, and the next step finds its place in my calendar. What the other apps and Google Tasks bring in lands here, sorted, and nothing is forgotten.**

## The line to calendar (agreed with the calendar chat, 2026-11-27)

- **todo owns the tasks:** title, note, size in minutes, part size, splittable, due date, earliest date, priority, area, the app and reference it came from; the inbox, the areas, the Google Tasks read-in, the sorting proposals and the door `/api/v1/tasks` for other apps.
- **calendar owns the planning:** the blocks (planned, done, skipped, pinned), minutes done, skips, when it last planned. The door for dates `/api/v1/dates` stays in calendar.
- **Done belongs to the person:** whichever app the person ticks it off in first wins, and the other follows.
- **Interface:** calendar reads `GET /api/v1/plannable?since=<cursor>` and reports back with `PUT /api/v1/tasks/{id}/progress`, using an app key of its own at todo. Without todo, calendar keeps planning what it last read. todo writes the exact shape in its architecture; the calendar chat corrects it.
- **Move:** calendar keeps its inbox until todo is live; then it moves in one planned step (small export and import; hardly any real data yet).

## Version 1.0

One milestone is open at a time. Each ends in something the owner can open on the phone.

| # | Milestone | Done when |
|---|---|---|
| 1 | **Today, chores and tasks** (base 1.0, look B2) | A person signs in (through the hub or with an account of the app). Today shows the week as a strip (dots: things due), then what is due today, late first, and the done ones greyed. One tap ticks an item off, with undo. An item is a chore (after the last time, a fixed rhythm or fixed weekdays) or a one-off task (maybe a due date and a size). It belongs to the household or is private, and sits in an area (household areas, plus private ones). One item shows how it comes back, last done, the usual gap, the last 30 days, and the last 12 months as one square per week in the colour of who did it; a forgotten completion can be entered afterwards. Light and dark, 375 px and wide. |
| 2 | **The family** | All adults of the household, each with an account (role per app from the hub, or local). A private item can be shared with chosen people; an item can be given to a person; a chore can rotate (whoever did it least is next; a person who is away is skipped). The numbers say who did what how often. |
| 3 | **Checklists and projects** | A checklist holds items without order or dates; a project holds ordered steps, and its next step shows on Today. Quick capture in one line. Reminders are pushes through the hub's notify (JulOS 0.36.0, scope `notify`), switchable per person and per item; the hub keeps limits, quiet hours and each person's choice per app. |
| 4 | **calendar plans todo's items** | The interface above works; calendar's inbox, areas and app door have moved into todo, and calendar plans from todo. Ticking off in either app shows in both. Per person a switch says whether todo's items go into the calendar. |
| 5 | **The AI** | Through the hub's AI, with a daily limit per person: a sentence becomes an item; a big task is split into steps with sizes (a proposal he confirms); new items get an area and a size proposed; once a week it points out what has been lying around or is skipped again and again. |
| 6 | **Everything comes in** | Google Tasks stays in step both ways (owner, 2026-12-03): create, change, tick and delete on either side ([GOOGLE-SYNC.md](GOOGLE-SYNC.md)). The other apps deliver through the door: `notes` (exams, homework, things from a note, with a link back), `renovate` (its steps), `receipts` (bills to pay); `pantry` owns the shopping list (todo shows a Shopping entry that opens pantry, and pantry may send "buy X" items); `life` reads what was done. The app opens inside the hub's window and describes itself (`/api/about`). |

### Done for 1.0 when all of this works, on the phone and wide

1. I open todo in the morning and see what is due today for me and for the household.
2. I tick off "clean the bathroom" and see it was done 4 times in the last 30 days, last by whom.
3. A chore rotates in the family, and each person gets a push when it is theirs, if they want one.
4. A big job is split into steps, and the next step has a place in my calendar.
5. What notes and Google Tasks bring in is in todo, sorted into areas.
6. Each person sees only their own tasks and what is shared with them.

## Rules that are special to this app

They come on top of the rulebook of the base (`docs/RULES.md`, `docs/CONTRACT.md`).

1. **An item belongs to the household or to a person.** A private item is seen only by its person and the people they share it with; nobody else, also not an administrator, and also not the AI (the AI is shown only what the asking person may see).
2. **The history is kept:** a completion is never deleted silently; it can be corrected or removed by hand, and the statistics come only from it.
3. **Google syncs both ways, for the person who connected it** (owner, 2026-12-03, replacing "only read"). The permission asked for is `tasks` (the one scope that writes); the design is [GOOGLE-SYNC.md](GOOGLE-SYNC.md), checked against Google's documentation. Each person connects their own Google account, picks the lists to sync, and can disconnect at once, which revokes the token and deletes the stored one. Only the person's own private items in a linked area travel; household items, history and numbers never leave todo.
4. **Other apps can only deliver** tasks of their own person and ask for the state of what they sent; they never read other tasks, never create areas, and one tap removes an app with everything it sent (as calendar's door today).
5. **Every change of the AI is a proposal** the person confirms, or can be taken back in one tap.
6. **todo works alone:** without calendar, without JulOS, without the AI.
7. **Nothing private in the repository:** no names of family members, no real tasks, chores or addresses, also not in tests and pictures.

## After 1.0: as good as Todoist and Google Tasks

The owner's order of 2026-12-19: To-Do does everything the two do, as well or better. The waves, what exists and what is missing: [PLAN-best-in-class.md](PLAN-best-in-class.md).

## Out of scope for 1.0

Other task services (Todoist, Microsoft To Do, Apple Reminders), work or team projects, Kanban boards, time tracking, reminders by place, attachments (a task links to a note in `notes` instead), the area apps themselves (`renovate`, `pantry`, `wishlist`, `life` are projects of their own), rewards or points, accounts for children, more than one household per installation.

## Open questions: decided (owner, 2026-11-27, in a form)

1. **When is a chore due next?** Both kinds; the default is "n days after it was last done" (the bathroom 7 days after the last clean), a fixed rhythm ("every Monday") can be chosen.
2. **The family's roles:** roles come from the hub (person or administrator per app). **An administrator manages accounts but never sees the private tasks of others.** Children are normal persons in 1.0.
3. **Rotation:** **whoever did it least is next** (counted from the history of that chore); a person marked as away is skipped; ties go in a fixed order.
4. **Areas:** ~~one list per person~~ replaced on 2026-11-30: household areas plus private ones.
5. **Order of the milestones:** as in the table: chores first, then the family, the move from calendar only in milestone 4.

## Decisions of the owner, 2026-11-30 and 2026-12-01 (forms in his chat)

- The core of todo stays as agreed. base was rebuilt because its code and architecture were not what he wanted; todo is therefore planned in the open, one topic at a time, and nothing is built before he says yes to the whole page.
- **One item with options** instead of four kinds (chore, task, list, project).
- **Household or private;** areas: household areas plus private ones; **only adults**; **one household per installation**.
- **Checklist and project** are two styles of an item that holds other items.
- **pantry owns the shopping list.**
- Links in 1.0: calendar, notes, pantry, renovate, receipts, life (all of them).
- **The look is B2** (light and dark, blue, every block labelled; the canvas "todo: three look directions"). His look feedback for all apps (denser, fewer number boxes, more modern) went to the base chief.
- **Start fresh on base 1.0**, not a migration of 0.2.1. **The first version: Today, chores and tasks** (milestone 1 above).
- **Household ↔ private and deleting** (2026-12-01): any adult may make a household item private, and any adult may delete a household item with its history (after a confirmation that says how much goes); only its owner makes a private item the household's.
