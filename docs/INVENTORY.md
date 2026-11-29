# Stock-taking: what exists for todo (2026-11-27)

Step 2 of the process, after the scope ([SCOPE.md](SCOPE.md), agreed 2026-11-27). Read only; nothing was changed in another repository. Paths are relative to each repository. Next: [ARCHITECTURE.md](ARCHITECTURE.md), reviewed by another chief.

## 1. calendar's tasks (the part that moves to todo in milestone 4)

calendar is live (0.2.0 since 2026-11-27), built on base **0.3.4**. Milestone 4 built the task inbox; 221 tests at the end of it. Per the agreed line, the task data and everything around it moves to todo; the planning stays.

### Code (`src/Calendar/Tasks/`, about 900 lines)

| File | Lines | What it does | Fate |
|---|---|---|---|
| `TaskStore.cs` | 159 | areas and tasks of a person (plain SQL, every statement names the owner), the locked upsert of a task an app sends, block done → minutes done | **moves** (task and area parts); `SetBlockStateAsync` and `ApplyBlockAsync` stay in calendar (planning state) |
| `TaskApi.cs` | 139 | `/api/areas`, `/api/tasks`, `/api/tasks/{id}/state` | **moves** |
| `AppKeys.cs` | 107 | the keys of other apps (`ck_<id>.<secret>`, SHA-256 only, constant time, limits per key and address) | **copied**: todo needs the same door; calendar keeps it for `/api/v1/dates`. Two apps need it, so it is a candidate for the base (rule 3 of BASE.md) |
| `AppApi.cs` | 148 | the door `/api/v1`: `PUT/DELETE/GET /tasks/{ref}`, `PUT/DELETE /dates/{ref}`, the keys page | **split**: the tasks half moves, the dates half stays |
| `TaskImport.cs` | 198 | the one-time read-in of Google Tasks (read only), import rows, accept | **moves and grows**: todo reads continuously (scope, milestone 6) |
| `Sorting.cs` | 148 | rules that propose area, size and date without AI; the AI path through the hub's gateway | **moves**; the rule sorter as it is, the AI part rewritten on todo's own AI client |

### Data (`src/Calendar/Migrations/`)

| Migration | Tables | Fate |
|---|---|---|
| `006_tasks.sql` | `area`, `task` (title, note, minutes, min part, splittable, due, not before, priority, state, source, source app and ref, minutes done, skip count); `entry.task_id` | `area` and the task columns move; `minutes_done`, `skip_count` and `entry.task_id` stay in calendar and refer to todo's task id |
| `007_app_keys.sql` | `app_key`; app dates on `entry` | copied (see `AppKeys.cs`) |
| `008_task_import.sql` | `task_import`, `task_proposal`, `ai_usage`; `google_oauth_flow.purpose` `'tasks'` | import and proposals move; `ai_usage` exists in both apps (each counts its own calls); the `tasks` purpose and the optional `tasks.readonly` scope leave calendar's Google token after the move |

What is in live: hardly anything, says the calendar chat (Google not yet set up, probably one account). No app key exists. A move of data is a small export and import at most; the architecture decides whether it is worth a tool or is done by hand.

### Depends on tasks inside calendar (must be rewired, not moved)

`Program.cs`, `Entries/EntryStore.cs`, `Plans/PlanStore.cs`, `Plans/PlanService.cs`, `Plans/PlanApi.cs`, `Plans/OverviewService.cs`, `Planner/DayPlanner.cs` (`PlanTasks`), `Ai/AiContext.cs` (up to 100 tasks into the AI context), `Ai/AiParse.cs` (`add_task` intent). After the move these read a local copy of what calendar last read from todo (`plannable`), so calendar keeps planning without todo.

### Pages and tests

- Pages: `wwwroot/tasks.js` (138 lines, the inbox), `wwwroot/import.js` (107, the read-in). Usable as a reference; todo's pages are new in the base's kit.
- Tests: `TaskTests` (101), `TaskPlanTests` (201), `PlannerTaskTests` (130), `SortingTests` (225), `TaskImportTests` (171), `AppDoorTests`. The task, sorting, import and door tests are the starting point for todo's; the planner tests stay in calendar.
- Decisions worth keeping (calendar `docs/DECISIONS.md`): Google Tasks field names and limits from the reference (`tasks.readonly`, at most 100 per page, `due` is a date only), the races closed in the door (one locked upsert, parallel first calls make one task), "deleting a key with its data" also removes the blocks.

### Not in calendar, new in todo

Recurring chores and their due rule, the **history of every completion** and the statistics from it (calendar only has `done_at` and minutes done), lists without a time, projects and steps, giving a task to another person, rotation ("whoever did it least"), shared lists, push reminders, continuous Google Tasks reading, the `plannable` and `progress` interface for calendar, a read interface for `life`.

## 2. The base (the base repository, 0.4.0 on 2026-11-27)

| Needed by todo | In the base today | Note |
|---|---|---|
| Accounts, own sign-in, sessions, invitations, one role per person | yes (`Base.Accounts`, AUTH-11 to AUTH-14) | the family is normal persons with role `member`; "an administrator never sees private tasks" is todo's own rule on top (SEC-03 has no rights per object, so todo checks ownership in every statement, as calendar does) |
| Sign-in through the hub, role from the hub | yes (`Base.Web/Hub`) | |
| Doors for other apps (SEC-07) | yes, the mechanism; the key check is each app's own | `AppKeys` from calendar is the second user → candidate for the base |
| Settings, about, health, shell, look, i18n | yes | |
| Push to people | **no** | CONTRACT stage 3 plans push through the hub (`POST /api/apps/notify`, app key with scope `notify`, limits 20 per app and hour, 5 per person and hour, outbox when the hub is away). Needed in milestone 3 |
| Background jobs (due chores, Google reading, push) | **no** | calendar runs its own (morning run, Google sync); todo needs one too → a second user, candidate for the base |
| AI client | **no** (calendar has its own in `Ai/`) | BASE.md plans one client in the base; until then todo copies calendar's |
| New app from the start project | `scripts/new-app.sh`, `sync-base.sh`, `check-app.sh` | used only after the architecture is reviewed |

## 3. JulOS (the hub)

- **Sign-in provider and roles:** the base reads the role from the hub at every sign-in (AUTH-13). "Roles per app in people management" is listed in CONTRACT as stage 3 work (effort M); whether JulOS offers it today is **not checked** → question to the JulOS chief before milestone 2 (the family).
- **AI gateway:** `/api/ai/v1` exists (`src/JulOS.Frontend/Ai/`); a key per app, typed in by the owner. Needed in milestone 5.
- **Push for apps:** no endpoint `/api/apps/notify` was found in JulOS's code; calendar's scope also waits for it ("once the hub offers that to apps"). → question to the JulOS chief before milestone 3. Until then todo's reminders are the calendar block only, or a Web Push of its own (decide in the architecture).

## 4. The other apps that touch tasks

| App | State | Tie to todo |
|---|---|---|
| `notes` (JuNotes) | live, own plan | delivers exams and hand-in dates (today planned against calendar's door); a learning plan with daily tasks up to an exam (PLAN.md, phase 3); a note can link to a task |
| `renovate` | only a handover | "rooms, tasks, costs, dates": its tasks are delivered into todo, its dates into calendar |
| `pantry` | only a handover | **overlap:** a shopping list is pantry's own area (life's scope draft says so), while todo's scope has "lists without a time (shopping, packing)". → to settle with the pantry chat when it exists; proposal: pantry owns the shopping list, todo the other lists, and pantry may deliver "buy X" tasks |
| `life` | scope questions | wants to read "tasks done" from todo for its overview → a read interface (counts per area and day, no titles unless allowed); belongs in the architecture |
| `receipts` | only a handover | delivers tasks (a bill to pay, a warranty to claim) through the door |

## 5. Questions this stock-taking raises (for the architecture, not the owner)

1. **One door or two kinds of keys:** calendar reads all open tasks of its persons (`plannable`) while other apps may only deliver. Proposal: one key table with a `can` list (`deliver`, `plan`), as calendar's `app_key.can` already has.
2. **Which id does calendar keep:** todo's task id (calendar stores it on its blocks) plus a version per task, so a changed task is re-planned and a deleted one is swept.
3. **Chores in calendar:** a chore with a due day is "plannable" like a task (size, due date); does each due occurrence become one plannable item? Proposal: yes, the occurrence is the item, its completion goes into the history.
4. **Who of the family does calendar plan for:** only persons who exist in both apps (matched by the hub's `sub`, never by name).
5. **Before milestone 2 and 3:** ask the JulOS chief about roles per app and push for apps; ask the base chief whether `AppKeys` and background jobs should go into the base first.
