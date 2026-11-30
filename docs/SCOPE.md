# Scope: what we build now

One page, to keep us on track. **This file says what we build and wins whenever a wish and this page disagree.** A new idea goes into `IDEAS.md`. The owner's answers are in [SCOPE-QUESTIONS.md](SCOPE-QUESTIONS.md) (two forms, 2026-11-27); the line to `calendar` was agreed with the calendar chat the same day.

Status: **agreed with the owner on 2026-11-27 (he said yes to the six milestones and decided open questions 1 to 3 and 5 in a form). Nothing is built, there is no repository.** Next: stock-taking (`docs/INVENTORY.md`: calendar's task code and data, which parts move), then `docs/ARCHITECTURE.md`, reviewed by another chief.

## What the owner wants

One place for everything that has to be done, for the whole family: what is next and which steps it needs, chores that come back by themselves, lists to tick off, and the tasks the other apps produce. And to know **when and how often** something was done (cleaning the bathroom, a part of the renovation).

## What this app is

`todo` holds the tasks of the family: one-off tasks, recurring chores, lists without a time and projects with steps. Every completion is kept, so it can say when something was last done and how often. `calendar` gives the tasks a time: it reads the open ones from todo and reports back what it planned and what was done. Other apps (`notes`, `receipts`, `pantry`, `renovate`, `life`) deliver their tasks into todo. todo works on its own: without calendar it is a task app, and without JulOS it has its own sign-in.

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
| 1 | **Chores with statistics** | The owner signs in (through the hub or with an account of the app). He makes a chore with a name, an area and how often it comes back (every n days or weeks, or on fixed weekdays). The list "today and overdue" shows what is due; one tap ticks it off, and the next time is worked out by itself. A chore shows when it was last done, how often in the last 30, 90 and 365 days, and the usual gap; a completion that was forgotten can be entered afterwards with its day. Phone first, also wide. |
| 2 | **The family** | More people of the family, each with an account (role per app from the hub, or local). Each person sees their own tasks and the lists shared with them. A task can be given to another person, who sees it at home. A chore can rotate between people (whoever did it least is next; a person who is away is skipped), and the statistics say who did it how often. |
| 3 | **Tasks, lists and reminders** | One-off tasks with a size and maybe a due date; lists without a time to tick off (shopping, packing, "someday"), shared or not; quick capture on the phone in one line. Reminders: todo sends a push through the hub for what is due (also chores and lists), **switchable** per person and per list or chore. Until the hub offers push to apps (not scheduled yet), reminders come only from the calendar block. |
| 4 | **calendar plans todo's tasks** | The interface above works; calendar's inbox, areas and app door have moved into todo, and calendar plans from todo. Ticking off in either app shows in both. Per person a switch says whether todo's tasks and chores go into the calendar (the calendar block is then the second kind of reminder). |
| 5 | **Projects and the AI** | A project has steps; the next open step is what todo shows and calendar plans. Through the hub's AI, with a daily limit per person: a sentence becomes a task; a big task is split into steps with sizes (as a proposal he confirms); new tasks get an area and a size proposed; once a week it points out what has been lying around or is skipped again and again. |
| 6 | **Everything comes in** | Google Tasks is read continuously, read only (new and finished tasks follow; nothing is ever written to Google). The other apps deliver through the door (first `notes`, then `receipts`, `pantry`, `renovate`, `life` as they come). The app opens inside the hub's window and describes itself (`/api/about`). |

### Done for 1.0 when all of this works, on the phone and wide

1. I open todo in the morning and see what is due today for me and for the household.
2. I tick off "clean the bathroom" and see it was done 4 times in the last 30 days, last by whom.
3. A chore rotates in the family, and each person gets a push when it is theirs, if they want one.
4. A big job is split into steps, and the next step has a place in my calendar.
5. What notes and Google Tasks bring in is in todo, sorted into areas.
6. Each person sees only their own tasks and what is shared with them.

## Rules that are special to this app

They come on top of the rulebook of the base (`docs/RULES.md`, `docs/CONTRACT.md`).

1. **A task belongs to a person or to a list that is shared;** nobody else sees it, also not an administrator, and also not the AI (the AI is shown only what the asking person may see).
2. **The history is kept:** a completion is never deleted silently; it can be corrected or removed by hand, and the statistics come only from it.
3. **Google is only read.** The permission asked for is `tasks.readonly`; the design proves it against Google's documentation. Each person connects their own Google account and can disconnect at once, which deletes the stored token.
4. **Other apps can only deliver** tasks of their own person and ask for the state of what they sent; they never read other tasks, never create areas, and one tap removes an app with everything it sent (as calendar's door today).
5. **Every change of the AI is a proposal** the person confirms, or can be taken back in one tap.
6. **todo works alone:** without calendar, without JulOS, without the AI.
7. **Nothing private in the repository:** no names of family members, no real tasks, chores or addresses, also not in tests and pictures.

## Out of scope for 1.0

Other task services (Todoist, Microsoft To Do, Apple Reminders), writing to Google Tasks, work or team projects, Kanban boards, time tracking, reminders by place, attachments (a task links to a note in `notes` instead), the area apps themselves (`renovate`, `pantry`, `wishlist`, `life` are projects of their own), rewards or points for children.

## Open questions: decided (owner, 2026-11-27, in a form)

1. **When is a chore due next?** Both kinds; the default is "n days after it was last done" (the bathroom 7 days after the last clean), a fixed rhythm ("every Monday") can be chosen.
2. **The family's roles:** roles come from the hub (person or administrator per app). **An administrator manages accounts but never sees the private tasks of others.** Children are normal persons in 1.0.
3. **Rotation:** **whoever did it least is next** (counted from the history of that chore); a person marked as away is skipped; ties go in a fixed order.
4. **Areas:** one list per person (as in calendar); the areas of a shared list belong to that list. Proposal, not asked separately; it stands unless the owner says otherwise.
5. **Order of the milestones:** as in the table: chores first, then the family, the move from calendar only in milestone 4.
