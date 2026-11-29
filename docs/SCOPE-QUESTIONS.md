# todo: scope questions (first draft, 2026-11-27)

Nothing is agreed and nothing is built. This draft collects what the owner and the calendar chat must decide before `docs/SCOPE.md` can be written.

## What exists already

`calendar` is live (0.2.0 since 2026-11-27) and has a full task inbox (milestone 4): areas with colours, tasks with a size in minutes, part size, splittable, due date, earliest date and priority; a one-time read-in of Google Tasks (read only) with sorting proposals (rules, or AI through the hub); and a door `/api/v1` where other apps deliver tasks and dates with a key per app (`PUT/DELETE/GET /tasks/{ref}`). Its planner turns open tasks into blocks in the free time, and done blocks count minutes toward the task. calendar's scope says: *"a small inbox here in 1.0; it moves to `todo` when that app exists."* JulOS's ideas list adds: notes links a note to a date or a task, and life and cooking read them.

So the question for `todo` is not "how do we store a task" but **what todo adds on top, and where the line to calendar runs**.

## Boundary with calendar (agreed with the calendar chat, 2026-11-27)

- **todo owns the tasks:** the inbox, areas, the Google Tasks read-in, the sorting proposals and the door `/api/v1/tasks` where other apps deliver tasks. Task data: title, note, minutes, part size, splittable, due date, earliest date, priority, area, source app and reference.
- **calendar only plans:** the blocks (planned, done, skipped, pinned), minutes done, skip count and when it last planned stay there. The door `/api/v1/dates` stays with calendar.
- **"Done" belongs to the person:** whichever side marks it first wins, and the other follows.
- **Interface (calendar's sketch, todo drafts it in the architecture):** calendar reads `GET /api/v1/plannable?since=<cursor>` (open tasks, a version per task, a new cursor) and reports back with `PUT /api/v1/tasks/{id}/progress {plannedOn, minutesDone, skips, done}`, signed in with its own app key at todo. Without todo, calendar keeps planning what it last read (rule 1 of the base: no app depends on another).
- **Move:** calendar keeps its inbox until todo is live, then it moves in one planned step. No real app uses the door yet and there are hardly any real tasks, so moving data is a small export and import at most.

## The owner's answers (form, 2026-11-27)

- **What todo is for:** all four: projects with steps, lists without a time, recurring chores, the collecting point of the other apps. In his words also: *what is next and which steps it needs*, and **statistics: how often and when did I do it** (cleaning the bathroom, parts of the renovation); closely tied to the other apps.
- **Who:** the family (more than calendar's two people).
- **AI:** all four: sort and size, split into steps, point out what is stuck, create from words.
- **Google Tasks:** read continuously (new tasks keep coming in), never write.

Second form, the same day:

- **Family:** shared lists, giving a task to another person, and chores that rotate (with statistics of who did it how often). Not "everything private".
- **Reminders:** both, and **each can be switched on or off**: the calendar block reminds through the phone's calendar, and todo itself sends a push through the hub (for things without a time).
- **First:** **recurring chores with statistics**: cleaning the bathroom and the like come back by themselves, he ticks them off and sees when and how often they were last done.

## Still open

1. **Capture:** quick on the phone, words to the AI, from a note in notes, share from other apps. Proposal: quick on the phone first, words to the AI with the AI milestone.
2. **Milestone order after the chores:** proposal: chores with statistics, then the family (shared lists, giving, rotation), then the move of calendar's inbox plus the interface for calendar, then projects with steps and the AI, then Google Tasks and the other apps.
3. For the architecture (not the owner): Google Tasks read continuously needs a Google connection of todo's own (calendar's token holds `tasks.readonly` today); the read-in moves with the inbox. Statistics need a history of every completion, not only a done flag. A family needs roles from JulOS and a rule for who sees which task (calendar's AI context may only see what its person may see).

## Out of scope for now (proposal)

Replacing Google Tasks for others, other task services (Todoist, Microsoft To Do), team or work projects, time tracking, Kanban boards.
