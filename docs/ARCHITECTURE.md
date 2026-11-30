# Architecture

How todo is built: milestone 1 as built, with sketches for later milestones. Reviewed on 2026-11-29 by the drift chief and on 2026-11-30 by todo's chief (all points taken in below); section 9 corrected by the calendar chat on 2026-11-29. Another chief reviews it before milestone 1 is released. What to build and why stands in [SCOPE.md](SCOPE.md); what exists in other repositories in [INVENTORY.md](INVENTORY.md). Rules are cited by number from [base/RULES.md](../base/RULES.md). German words in this file are the German texts of keys (I18N-01), given as examples.

## 1. Shape

One container plus PostgreSQL (OPS-01), built on the base copy in `base/`. Plain SQL, every statement names the owner (DATA-01, DATA-03). The browser side is plain modules with the base's kit (CODE-06, CODE-07). The example feature `Items/` is gone (migration `002` drops `items`).

| Folder | What |
|---|---|
| `src/Todo/Chores/` | `ChoreStore` (SQL), `ChoreEndpoints` (API), `Recurrence` (pure: when is it due next), `ChoreStats` (pure: counts and the usual gap), `PersonDay` (the person's today) |
| `src/Todo/Areas/` | `AreaStore`, `AreaEndpoints` |
| `src/Todo/Migrations/` | `002_chores.sql` and on |
| `src/Todo/wwwroot/` | `app.js` (frame, settings), `chores.js` (pages), `i18n/` |
| `tests/Todo.Tests/` | `Recurrence` and `ChoreStats` as pure logic; `OwnerTests` against a real PostgreSQL, one schema per test (`scripts/test.sh`, TEST-01) |

## 2. Days and time zones

A chore is due on a **day**, not at an instant. The server stores instants in UTC (`timestamptz`) and days as `date` in the person's own time zone.

- The person's zone is the setting `todo.zone` (OPS-03; its `SettingRule` accepts only names `TimeZoneInfo.TryFindSystemTimeZoneById` knows, at most 64 characters). While it is unset, `Europe/Berlin` applies; the browser sets it once from `Intl.DateTimeFormat().resolvedOptions().timeZone` when it is unset, and the settings page changes it. A name the server does not know is refused and the default stays (no failure). The runtime image has the zone data (checked on the stack with `Europe/Berlin` and a made-up name).
- **The stored zone decides the day, not the device.** "Today" is computed on the server from the `TimeProvider` (CODE-05) and that zone; every answer carries `today`. The today page draws itself again when the person comes back to it after ten minutes or more (a page open over midnight).
- **A stopgap for the base (CODE-07):** a person's time zone with one helper for "today" belongs in the base (calendar has one, todo is the second app, and the two exchange local days). Announced to the base chief; todo switches when the base has it: at the switch to base 0.6.0, `todo.zone` is renamed to the base's setting key by a small migration of the setting (the stored value is kept). Until then calendar and todo must use the same zone for the same person (section 9).
- A completion keeps both: `done_at` (the instant, for order) and `done_on` (the local day, for due dates and statistics). `done_on` is the day the person lived and is never recomputed when the zone changes. A completion entered afterwards has only a day: its `done_at` is noon of that day in the zone; ties are broken by `id` (the history's cursor is `(done_on, done_at, id)`, LIST-01).
- Instants written by the app (`done_at`, `entered_at`) come from the `TimeProvider`. `created_at` and `updated_at` use the database's `now()`, as the base's own tables do; nothing reads them for a decision.

## 3. Tables (milestone 1)

As in `src/Todo/Migrations/002_chores.sql`:

```sql
create table area (
  id         uuid primary key,                       -- UUID v7 (Ids.New)
  user_id    uuid not null references users (id) on delete cascade,
  name       text not null,                          -- 1..60, unique per person without regard to case
  icon       text not null default 'home',           -- a name of icons.js, checked on the server (KIT-01; see below)
  cat        smallint not null default 0 check (cat between 0 and 9),   -- category colour --cat-N
  created_at timestamptz not null default now(),
  unique (user_id, id)                               -- target of chore's key with its owner
);
create unique index area_name_idx on area (user_id, lower(name));

create table chore (
  id         uuid primary key,
  user_id    uuid not null references users (id) on delete cascade,
  area_id    uuid,
  name       text not null,                          -- 1..120
  note       text not null default '',               -- 0..2000
  rule_kind  text not null check (rule_kind in ('after', 'every', 'weekdays')),   -- the recurring rule (section 4)
  rule_n     smallint not null default 1 check (rule_n between 1 and 365),
  rule_unit  text not null default 'day' check (rule_unit in ('day', 'week', 'month')),
  rule_days  smallint not null default 0 check (rule_days between 0 and 127),     -- weekdays as bits, Monday = 1 … Sunday = 64
  starts_on  date not null,                          -- first due day; anchor of a fixed rhythm; nothing is due before it
  paused     boolean not null default false,
  minutes    smallint check (minutes between 1 and 600),   -- size, for calendar later (optional)
  version    int not null default 1,                 -- +1 on every change of the chore or its history: the guard of edit and delete
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  foreign key (user_id, area_id) references area (user_id, id) on delete set null (area_id),   -- never another person's area
  check (rule_kind <> 'weekdays' or rule_days > 0)
);

-- the history: every completion, the only source of the statistics (scope rule 2)
create table completion (
  id         uuid primary key,                       -- made by the page (UUID v7): the same request twice makes one completion
  chore_id   uuid not null references chore (id) on delete cascade,
  user_id    uuid references users (id) on delete set null,   -- who did it; deleting that account leaves the history as it is
  done_on    date not null,                          -- the local day
  done_at    timestamptz not null,
  entered_at timestamptz not null default now(),
  due_on     date,                                   -- the due day it settled
  source     text not null default 'tap' check (source in ('tap', 'later', 'calendar')),
  note       text not null default '' check (length(note) <= 500)
);
create index completion_chore_idx on completion (chore_id, done_on desc, done_at desc);
```

- **The due day is not stored**; it is derived from the rule and the history (section 4) on every read. Nothing goes stale, and time alone never changes a row.
- **The symbol of an area** is checked on the server against a list of household icons copied into `AreaEndpoints`. The base will offer icon packs per app; then the server checks against the pack the app uses, not against a copied list. The code stays as it is until the base has the packs.
- **A completion is part of its chore** (the app's rule on top of DATA-03): it is seen and removed by the chore's owner, whoever made it; `completion.user_id` is only who did it. Every statement reaches a completion through `chore.user_id = $me`, never through `completion.user_id`. On a shared chore (milestone 2) the owner may remove any completion, the other person only their own.
- **An administrator never sees the private chores, tasks or completions of others** (the owner's decision, scope question 2). Deleting a person is the only act of an administrator on their data. No endpoint reads another person's rows by role; every statement names the person who asks. Test: `OwnerTests.An_admin_sees_no_chore_or_completion_of_another_person`, widened to lists and tasks in milestone 2.
- **Deleting a completion** is a deliberate act with a confirmation (DIALOG-01); nothing deletes one silently (scope rule 2). A removed completion waits ten minutes in `completion_trash` (migration `003`); the undo, `POST /api/completions/{id}/restore` without a body, puts back exactly that row for the chore's owner, so nobody can write a made-up history through it. Old rows are swept at every removal and restore. Deleting a chore deletes its history after a confirmation that says how many completions go with it, guarded by its version; pausing keeps everything.

## 4. The recurring rule

Three kinds; the default is `after` (owner, scope question 1). Weeks start on Monday (the bits: Monday = 1 … Sunday = 64; .NET's `DayOfWeek` counts Sunday as 0, `Recurrence.DayBit` maps it, tested).

| Kind | Meaning | Next due day |
|---|---|---|
| `after` | n days/weeks/months **after it was last done** ("bathroom 7 days after the last clean") | newest `done_on + n·unit`; never done: `starts_on` |
| `every` | a fixed rhythm from `starts_on` ("every 2 weeks from Monday 2 Dec") | the first day of the rhythm strictly after the newest of all `done_on` and `due_on`: a late completion does not shift the rhythm, an early one settles the day it was due for |
| `weekdays` | on fixed weekdays ("Mon and Thu"), every `rule_n` weeks counted from the week of `starts_on` | the first chosen day strictly after the newest of all `done_on` and `due_on` |

- **Nothing is due before `starts_on`**, for every kind: moving the start into the future postpones a chore, also one with older history. Changing the kind or n of a chore keeps its history and `starts_on`; the new rule applies from the history as it stands.
- **Every completion stores the due day it settled** (`due_on`). For a tap: the day it is due now (so "every Monday", ticked on Saturday for the coming Monday, settles that Monday and is next due a week later). For an entry afterwards: the day it was due as the history stood before that day (so a Thursday entry is late for last Monday, not early for the next); an entry for a day before `starts_on` settles nothing.
- Months always step from the anchor (`starts_on` + k·n months), never from the previous day; a day past the month's end clamps to its last day (31 Jan, 28 Feb, 31 Mar).
- **Overdue** = due day < today; **due** = today; **soon** = within the next 7 days. An overdue `every` or `weekdays` chore is due **once**, not once per missed day.
- A paused chore is never due; it can still be ticked off or entered afterwards (the history is what happened) and stays paused. The page offers "Erledigt" only while it runs.
- `Recurrence.Next(rule, startsOn, lastDoneOn?, lastDueOn?) -> DateOnly` is a pure function with table tests (TEST-01).

## 5. Statistics (from the history only)

Computed on read:

- **last**: the newest `done_on` ("vor 3 Tagen"); who did it follows in milestone 2.
- **count 30 / 90 / 365**: completions with `today − N < done_on ≤ today`. Two completions on one day count as two.
- **usual gap**: the **median** of the last 10 gaps between distinct `done_on`, none older than three years, so it works for a yearly chore and shows the present habit of a daily one. It needs three distinct days (two gaps), else the page shows "–". Of an even count it is the mean of the middle two, rounded to whole days on the page. The median, not the mean, so one forgotten month does not distort it.
- **per month**: completions in each of the last 12 months, for the bar of the year.
- **on time** (later): share of completions with `done_on ≤ due_on`.

The list loads the counts and the newest day for all chores of the person in one statement (a lateral join through `chore.user_id = $me`); the gap and the months are computed in C# from the days of one chore (at most 2000) on its detail page.

## 6. API (milestone 1)

All under `/api`, behind the guard with a session (SEC-03, SEC-04), input through a `Validator` (FORM-02), failures as `Error` with a code that has a text (CODE-04, I18N-02).

| Method and path | What |
|---|---|
| `GET /api/today` | what is overdue, due today and in the next 7 days, the most urgent first: `{ today, items[], more }`, clamped to 200 items (LIST-01; `more` says the rest is in the list of all chores). The derived due day cannot be a SQL key, so the server loads the person's chores and sorts in C# |
| `GET /api/chores?area=&cursor=&limit=` | all chores with their state, by name (LIST-01, cursor `(lower(name), id)`) |
| `GET /api/chores/{id}` | one chore with its numbers and the newest 50 completions; `GET /api/chores/{id}/completions?cursor=` for older ones |
| `POST /api/chores`, `PUT /api/chores/{id}`, `DELETE /api/chores/{id}?version=` | create, change, delete. `PUT` and `DELETE` carry the version the page showed; a chore that changed meanwhile (a tick on another device) answers 409 `chore.changed` |
| `PUT /api/chores/{id}/paused` | pause or resume |
| `POST /api/chores/{id}/done` | tick off: `{ id, on?, note? }`. `id` is made by the page (UUID v7); the same id again on the same chore changes nothing, an id used on another of the person's chores answers 409 `completion.taken`, an id used anywhere else answers 404 (nothing about other people's rows leaks). Without `on` it is today (`source = 'tap'`); with an earlier `on` (not in the future, at most three years back) it is entered afterwards (`'later'`). Answers `{ chore, completion }` |
| `DELETE /api/completions/{id}` | remove one completion into the trash, reached through the chore's owner |
| `POST /api/completions/{id}/restore` | the undo of a removal, without a body: the same row back within ten minutes, else 404 |
| `GET/POST/PUT/DELETE /api/areas…` | the areas of the person; a name is unique without regard to case (`field.taken`) |

**Tested** (`OwnerTests`, against PostgreSQL): another person reads, ticks, enters afterwards, restores, edits, pauses or deletes nothing of a chore, its history or its area, the administrator included, in both directions (DATA-03); an area of another person is refused, also by the database's key; the same completion id twice makes one completion, an id of another own chore gives `completion.taken`, of another person's chore 404; edit and delete of an older version answer `chore.changed`; the undo puts back the same row for its owner only and only within ten minutes; deleting the person who did a completion leaves the history.

## 7. Pages of milestone 1

Both the phone and a wide screen are perfect; a page may lean one way (the owner's wording of 2026-11-29, MOBILE-01, MOBILE-02): **Heute** leans to the phone (one tap from the pocket), the **Aufgaben** table to a wide screen (it shows more columns there and two lines per row on a phone). All from the kit (`shell()`, `table()`, `chips()`, `numberStrip()`, `avatar()`, `openDialog()`, `confirmDialog()`, `field()`, `segmented()`, `emptyState()`, `toast()`, `actionBar()`).

1. **Heute** (`#/`): cards Überfällig, Heute dran, Die nächsten 7 Tage; two columns on a wide screen. Each row: a round tick button (44 px) at the left, the name (a link to the chore), below it the area and "2 Tage überfällig" / "zuletzt vor 6 Tagen" / "in 3 Tagen", the area's mark at the right. One tap ticks it off with a toast "„…“ erledigt · Rückgängig". Empty states for "nothing yet" and "all done". The add button stands in the `actionBar()`.
2. **Aufgaben** (`#/chores`): every chore as a `table()`, filter chips by area, columns name, due, rule, area, last done, count 30 days (the last ones only where the table is wide), "Erledigt" as the row's main action.
3. **Eine Aufgabe** (`#/chores/:id`): the due day as a badge and a date, when it was last done, "Nachtragen" and "Erledigt"; a `numberStrip()` with 30 Tage, 90 Tage, ein Jahr, üblicher Abstand (a 2×2 grid on a phone, so the usual gap is never hidden behind a sideways scroll); bars of the year by month, one per month with its count; the history with "nachgetragen" and "n Tage zu spät", each with remove; delete and pause at the bottom.
4. **Nachtragen**: a dialog with a date field (default yesterday, not in the future) and a note.
5. **Neue Aufgabe / bearbeiten**: a dialog: name, area (with "Neuer Bereich …" in place), how it comes back (`segmented()`: Nach Erledigung / Rhythmus / Wochentage, with a line that explains the choice), n and unit or the weekday chips, first due day, note.
6. **Einstellungen**: the base cards plus the areas (name, symbol, colour) and the time zone.

**Stopgaps for the base (CODE-07):** the 2×2 grid of the four numbers on a phone (`.stats-grid` in `app.css`; dropped at the sync to base 0.5.1, which makes four boxes a grid by itself), the bars per month (`monthBars()` in `chores.js`, `.month-bars` in `app.css`; the base's `chart()` draws only smooth areas, which make bumps between separate monthly counts; replaced by the bars of `chart()` in base 0.5.2), and the round tick button (`tickButton()` in `chores.js`, `.tick-button` in `app.css`) is not in the catalogue; announced to the base chief. It stays until base 0.5.1 has it, then todo switches and removes its own.

## 8. Later milestones (sketch)

- **Milestone 2, the family:** the roles come from the hub. JulOS has roles per app since 0.25.0: the ID token carries `role` (one value for this app), `sub`, `amr`, `sid`, and the hub sends a back-channel logout (JulOS `docs/SIGN-IN.md`, "Claims of the ID token"; AUTH-13, AUTH-14). JulOS still marks its sign-in centre as not released: todo builds against it, but it is not final until JulOS says so. The rule of section 3 holds for every new table: no endpoint, the `admin` role included, returns another person's rows unless they are shared with the caller (test `PrivacyTests.An_admin_sees_no_chore_task_or_completion_of_another_person`, also for lists and tasks). `chore_share (chore_id, user_id, can)` and `list_share` per DATA-03; `chore.rotate boolean` and `person_away (user_id, from, to)`; the next person is whoever has the fewest completions of that chore in the rotation window, ties in a fixed order (scope question 3). Completions carry the person who did it already (`on delete set null`).
- **Milestone 3:** `task` (one-off, size, due), `list` and `list_item`; reminders switchable per person and per chore or list. They depend on push for apps in the hub (`POST /api/apps/notify`), which JulOS has not built and has no date for (JulOS chief, 2026-11-30). **Reminders come only from the calendar block until the hub offers notify.**
- **Milestone 4:** calendar's inbox, areas and app door move into todo; calendar's area `hue` (an angle) maps to todo's `cat` (one of the ten category colours, the nearest hue).
- **Milestone 5:** `project` and steps as tasks with a `parent_id`; the AI through the hub's gateway, all changes as proposals.
- **Milestone 6:** the door `/api/v1/tasks` (SEC-07) with `app_key` (`can`: `deliver`, `plan`), Google Tasks read only (`tasks.readonly`).

## 9. The interface for calendar (milestone 4; corrected by the calendar chat on 2026-11-29)

A door of its own (SEC-07) under `/api/v1`, an app key of calendar's with `can = {plan}`, one key per installation of calendar. Built in milestone 4, not before.

**Persons.** One key must not see the whole family. calendar registers its people with `PUT /api/v1/planners { "subs": ["…"] }`: the hub `sub` of each of calendar's people who signed in through the hub. todo answers only for registered subs that exist in todo too (matched by `sub`, never by name) and whose switch "my tasks go to the calendar" is on. An item whose person is unregistered or switched off comes once as `gone`. calendar ignores a sub it does not know.

**Only people of the hub.** Planning across the two apps works only for people who sign in through the hub in both apps; local accounts are never matched (by `sub` only, AUTH-13).

**The key of an item** is `(id, occurrence)`. A task has `occurrence: null`; a chore has the due day it stands for. calendar stores `source_ref = "task:<id>"` or `"chore:<id>:<occurrence>"`. An id never changes and is never used again.

```
GET /api/v1/plannable                    full read: every open item, no done or gone ones; calendar removes what is missing
GET /api/v1/plannable?since=<cursor>     changes since the cursor
200 { "items": [ {
        "id": "uuid", "kind": "task" | "chore",
        "occurrence": "2026-12-02" | null,
        "version": 7,                    // per item, strictly growing, also for chores
        "sub": "hub-subject",
        "title": "…", "area": { "id": "uuid", "name": "…" },
        "minutes": 30 | null,            // null: calendar plans 30 and marks the block as estimated
        "minPart": 15 | null, "splittable": false,
        "due": "2026-12-02" | null, "notBefore": null,   // local dates of the person
        "priority": 2,                   // 1 to 3, 2 is the default (calendar's range)
        "state": "open" | "done" | "gone"
      } ],
      "next": "<opaque cursor>" }
410 { "code": "cursor_expired" }        calendar then does a full read
```

- **The cursor is opaque.** Behind it stands a change sequence (`change_seq bigint` from one sequence, set on every change of a plannable item). A read hands out only rows below the oldest transaction still running (`pg_snapshot_xmin(pg_current_snapshot())`, the row's `xmin` noted with it), so a transaction that commits later never falls behind a cursor that was already passed. With nothing new the answer is 200 with empty `items` and the same `next`; calendar asks about once a minute and is idempotent on `(id, occurrence, version)`.
- **The version** grows when title, minutes, minPart, splittable, due, notBefore, priority or state change (an area rename may raise it too; then it touches every chore that shows that name).
- **Tombstones.** A deleted chore or task has no row left, so its end is written to a small table (`gone (kind, id, occurrence, change_seq)`) that the cursor reads too. An occurrence that a tick settled is sent from its completion (`due_on`) with `state: "done"`, not inferred from the chore's higher version.
- **Days.** `occurrence` and `due` are local days of the person; todo and calendar must use the same zone for that person, or the item names its zone (decided in milestone 4, best through the base's person zone of section 2).
- **A chore** yields only its next occurrence. When it moves on (done, skipped, or its day passed and a new one is due), the old occurrence is sent once with `state: "done"` or `"gone"`, then the new occurrence arrives as a new item.
- **Never a note.** No note field reaches calendar: it could reach calendar's AI (scope rule 1).

```
PUT /api/v1/items/{id}/{occurrence | "-"}/progress
{ "state": "planned" | "done" | "skipped", "plannedFor": "2026-12-02" | null,
  "minutesDone": 30, "skips": 1, "at": "2026-12-02T09:30:00Z" }
200 { "state": "done", "version": 8 }   410 for an item that is gone or deleted (calendar removes its blocks)
```

- A report is calendar telling what happened, not an edit: **no version guard.** `planned` and `skipped` are last-write-wins by `at`; `done` is idempotent (a second one changes nothing). The answer's version lets calendar recognise its own echo.
- `done` writes a completion with `source = 'calendar'` and, for a chore, the next occurrence follows in `plannable`. When the person ticks it off in todo first, calendar learns it from `plannable` (`state: "done"`) and marks its block done, not removed. The first app to tick it off wins (scope).
- Without todo, calendar keeps planning what it last read (CODE-01); its reports wait in its outbox and are sent oldest first, `at` keeps the order.
- **Open for the owner (milestone 4):** a task without minutes: planned with 30 (calendar's proposal), or not planned at all.

## 10. Decided in the review (2026-11-29)

1. **The due day is derived**, not stored on the chore; `version` and the change time drive the calendar cursor, the settled day is stored on each completion (section 4), and tombstones carry what has no row (section 9).
2. **The time zone belongs in the base** as a person setting with one helper for "today"; `todo.zone` is a marked stopgap until then (section 2), announced to the base chief.
3. **The usual gap is the median of the last 10 gaps**, none older than three years (section 5; the drift chief's proposal, agreed by todo's chief).
