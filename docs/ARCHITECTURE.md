# Architecture

How todo is built. Draft of 2026-11-29 for milestone 1, with sketches for later milestones. **Not reviewed yet:** another chief reviews it, and the calendar chat corrects section 6. What to build and why stands in [SCOPE.md](SCOPE.md); what exists in other repositories in [INVENTORY.md](INVENTORY.md). Rules are cited by number from [base/RULES.md](../base/RULES.md).

## 1. Shape

One container plus PostgreSQL (OPS-01), built on the base copy in `base/`. Plain SQL, every statement names the owner (DATA-01, DATA-03). The browser side is plain modules with the base's kit (CODE-06, CODE-07). The example feature `Items/` goes away with milestone 1 (migration `002` drops `items`).

| Folder | What |
|---|---|
| `src/Todo/Chores/` | `ChoreStore` (SQL), `ChoreEndpoints` (API), `Recurrence` (pure: when is it due next), `ChoreStats` (pure: counts and the usual gap) |
| `src/Todo/Areas/` | `AreaStore`, `AreaEndpoints` |
| `src/Todo/Migrations/` | `002_chores.sql` and on |
| `src/Todo/wwwroot/` | `app.js` (frame and routes), `chores.js` (pages), `i18n/` |
| `tests/Todo.Tests/` | `Recurrence` and `ChoreStats` as pure logic, the store against a real PostgreSQL (TEST-01) |

## 2. Days and time zones

A chore is due on a **day**, not at an instant. The server stores instants in UTC (`timestamptz`) and days as `date` in the person's own time zone.

- The person's zone is a setting `todo.zone` (OPS-03, `SettingRule` that accepts only names `TimeZoneInfo.TryFindSystemTimeZoneById` knows, at most 64 characters). The browser sets it once from `Intl.DateTimeFormat().resolvedOptions().timeZone` when it is still empty, and the settings page shows it. Default: `Europe/Berlin`.
- "Today" is computed on the server from the `TimeProvider` (CODE-05) and that zone. Tests set the time with `ManualTime`.
- A completion keeps both: `done_at` (the instant, for order and "last by whom") and `done_on` (the local day, for due dates and statistics). A completion entered afterwards has only a day; its `done_at` is noon of that day in the zone, and `entered_at` says when it was typed in.

## 3. Tables (milestone 1)

```sql
-- 002_chores.sql
create table area (
  id         uuid primary key,                       -- UUID v7 (Ids.New)
  user_id    uuid not null references users (id) on delete cascade,
  name       text not null,                          -- 1..60
  icon       text not null default 'home',           -- a name of icons.js (KIT-01)
  cat        smallint not null default 0 check (cat between 0 and 9),   -- category colour --cat-N
  sort       int not null default 0,
  created_at timestamptz not null default now(),
  unique (user_id, name)
);

create table chore (
  id         uuid primary key,
  user_id    uuid not null references users (id) on delete cascade,
  area_id    uuid references area (id) on delete set null,
  name       text not null,                          -- 1..120
  note       text not null default '',               -- 0..2000
  -- the recurring rule (section 4)
  rule_kind  text not null check (rule_kind in ('after', 'every', 'weekdays')),
  rule_n     smallint not null default 1 check (rule_n between 1 and 365),
  rule_unit  text not null default 'day' check (rule_unit in ('day', 'week', 'month')),
  rule_days  smallint not null default 0 check (rule_days between 0 and 127),   -- weekdays as bits, Monday = 1 … Sunday = 64
  starts_on  date not null,                          -- first due day; anchor of a fixed rhythm
  paused     boolean not null default false,
  minutes    smallint check (minutes between 1 and 600),   -- size, for calendar later (optional)
  version    int not null default 1,                 -- +1 on every change of the chore or its history (calendar, section 6)
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now()
);
create index chore_user_idx on chore (user_id, id);

-- the history: every completion, the only source of the statistics (scope rule 2)
create table completion (
  id         uuid primary key,
  chore_id   uuid not null references chore (id) on delete cascade,
  user_id    uuid not null references users (id) on delete cascade,   -- who did it (milestone 2: another person of a shared chore)
  done_on    date not null,                          -- the local day
  done_at    timestamptz not null,
  entered_at timestamptz not null default now(),
  source     text not null default 'tap' check (source in ('tap', 'later', 'calendar')),
  note       text not null default ''
);
create index completion_chore_idx on completion (chore_id, done_on desc, done_at desc);
```

- **The due day is not stored**; it is derived from the rule and the last completion (section 4) on every read. A person has tens of chores, not thousands, so this is cheap, and nothing can go stale. A snoozed chore ("not today") is a later milestone (`chore.not_before date`).
- **Deleting a completion** is a deliberate act with a confirmation (DIALOG-01) and an undo toast; nothing deletes one silently (scope rule 2). Deleting a chore deletes its history after a confirmation that says how many completions go with it; pausing keeps everything.
- Every statement names `user_id` of the signed-in person (DATA-03); `completion` is reached only through a `chore` of that person in milestone 1.

## 4. The recurring rule

Three kinds; the default is `after` (owner, scope question 1).

| Kind | Meaning | Next due day |
|---|---|---|
| `after` | n days/weeks/months **after it was last done** ("bathroom 7 days after the last clean") | `last.done_on + n·unit`; never done: `starts_on` |
| `every` | a fixed rhythm from `starts_on` ("every 2 weeks from Monday 2 Dec") | the first day of the rhythm after `last.done_on` (a late completion does not shift the rhythm); never done: `starts_on` |
| `weekdays` | on fixed weekdays ("Mon and Thu"), `rule_days` bits, every `rule_n` weeks counted from the week of `starts_on` | the first such day after `last.done_on` (or from `starts_on`) |

- Months add calendar months and clamp to the month's last day (31 Jan + 1 month = 28/29 Feb), then keep the original day of `starts_on` for the next step of an `every` rule.
- **Overdue** = due day < today; **due** = today; **soon** = within the next 7 days. Overdue chores show how many days late. An overdue `every` or `weekdays` chore is due **once**, not once per missed day: ticking it off moves it to the next day of its rhythm after the completion.
- Ticking off a chore that is not yet due is allowed (done early); for `after` the next day counts from that completion.
- `Recurrence.Next(rule, startsOn, lastDoneOn?) -> DateOnly` is a pure function with table tests (TEST-01), the most important tests of the app.

## 5. Statistics (from the history only)

`ChoreStats.Of(completions, today)` per chore, computed on read:

- **last**: the newest `done_on` and who (milestone 2), shown as "vor 3 Tagen".
- **count 30 / 90 / 365**: completions with `done_on > today − N`. Two completions on one day count as two.
- **usual gap**: the **median** of the gaps in days between consecutive distinct `done_on` of the last 365 days (at least 2 completions, else "noch zu wenig Daten"). The median, not the mean, so one forgotten month does not distort it. Shown beside the rule: "alle 7 Tage geplant, üblich 9 Tage".
- **on time**: share of completions done on or before their due day (later; needs the due day at completion time, so `completion.due_on date` is stored from the start, null for entries afterwards).

The list loads the numbers for all chores in one statement (`count(*) filter (where done_on > $today - 30)` …, grouped by `chore_id`); the gap is computed in C# from the `done_on` of one chore on its detail page.

## 6. API (milestone 1)

All under `/api`, behind the guard with a session (SEC-03, SEC-04), input through a `Validator` (FORM-02), failures as `Error` with a code that has a text (CODE-04, I18N-02).

| Method and path | What |
|---|---|
| `GET /api/today` | due and overdue chores of today, then the next 7 days: `{ today, overdue[], due[], soon[] }`, each with area, rule, due day, last, counts |
| `GET /api/chores?area=&cursor=` | all chores with their state (LIST-01 cursor by name then id) |
| `GET /api/chores/{id}` | one chore with stats and the newest 50 completions; `GET /api/chores/{id}/completions?cursor=` for older ones |
| `POST /api/chores`, `PUT /api/chores/{id}`, `DELETE /api/chores/{id}` | create, change, delete (DELETE needs `?confirm=<count of completions>`, so a stale page cannot delete more than it showed) |
| `POST /api/chores/{id}/done` | tick off: `{ on?: date, note? }`; without `on` it is today and `source = 'tap'`, with `on` (not in the future, at most 365 days back) `source = 'later'`. Answers the chore with its new due day and stats. Twice in one second for one chore makes one completion (the tap that arrives twice) |
| `DELETE /api/completions/{id}` | remove one completion (confirmed in the page, undo through `POST …/done` with the same day) |
| `GET/POST/PUT/DELETE /api/areas…` | the areas of the person |

## 7. Pages of milestone 1

Phone first (MOBILE-01, MOBILE-02), all from the kit (`shell()`, `table()`, `chips()`, `foldCard()`, `numberStrip()`, `spark()`, `openDialog()`, `field()`, `emptyState()`, `toast()`, `actionBar()`).

1. **Heute** (`#/`): sections Überfällig, Heute, Bald. Each row: a round tick button (44 px) at the left, the name, below it the area and "seit 3 Tagen fällig" / "zuletzt vor 6 Tagen". One tap ticks it off: the row lights (`flash()`) and leaves with a toast "Erledigt · Rückgängig". Empty state: "Alles erledigt" with a link to the chores. The add button stands in the `actionBar()`.
2. **Aufgaben** (`#/chores`): every chore as a `table()`, filter chips by area, columns name, area, rule, next due, last done, count 30 days (wide only). A paused chore is greyed.
3. **Eine Aufgabe** (`#/chores/:id`): the head with name, area, rule and next due; a `numberStrip()` with "30 Tage", "90 Tage", "365 Tage", "üblicher Abstand"; a small bar of completions per month over a year (`chart()` or `spark()`); the history as a list by day with "nachgetragen" marked; buttons "Erledigt", "Nachtragen", edit, pause, delete.
4. **Nachtragen**: a dialog with a date field (default yesterday, not in the future) and a note.
5. **Neue Aufgabe / bearbeiten**: a dialog: name, area (a `select` with "Neuer Bereich…"), how often (`segmented()`: "nach dem letzten Mal" / "fester Rhythmus" / "an Wochentagen"), n and unit, weekday chips, first due day, note.
6. **Einstellungen**: the base cards plus the areas (name, icon, colour) and the time zone.

## 8. Later milestones (sketch)

- **Milestone 2, the family:** `chore_share (chore_id, user_id, can)` and `list_share` per DATA-03; `chore.rotate boolean` and `person_away (user_id, from, to)`; the next person is whoever has the fewest completions of that chore in the rotation window, ties in a fixed order (scope question 3). Completions carry the person who did it already.
- **Milestone 3:** `task` (one-off, size, due), `list` and `list_item`; reminders through the hub's notify outbox when it exists, switchable per person and per chore or list.
- **Milestone 5:** `project` and steps as tasks with a `parent_id`; the AI through the hub's gateway, all changes as proposals.
- **Milestone 6:** the door `/api/v1/tasks` (SEC-07) with `app_key` (`can`: `deliver`, `plan`), Google Tasks read only (`tasks.readonly`).

## 9. The interface for calendar (sketch for milestone 4; the calendar chat corrects it)

A door of its own (SEC-07) under `/api/v1`, an app key of calendar's with `can = {plan}`, one key per installation of calendar. Persons are matched by the hub's `sub`, never by name (INVENTORY question 4); a person who exists in only one app is not planned. Per person a switch says whether todo's items go to calendar at all (scope, milestone 4).

```
GET /api/v1/plannable?since=<cursor>&limit=200
200 { "items": [ {
        "id": "uuid",                  // todo's id of the task or of the chore
        "kind": "task" | "chore",
        "occurrence": "2026-12-02",    // chores: the due day this item stands for; null for a task
        "version": 7,                  // grows with every change; calendar re-plans when it grows
        "sub": "hub-subject",          // whose it is
        "title": "…", "area": { "id": "uuid", "name": "…" },
        "minutes": 30, "minPart": 15, "splittable": false,
        "due": "2026-12-02", "notBefore": null, "priority": 0,
        "state": "open" | "done" | "deleted"   // deleted and done come once so calendar can sweep
      } ],
      "next": "<cursor>", "more": false }
```

- The cursor is the largest `(changed_at, id)` seen; calendar keeps it and asks again. A chore yields one item per due occurrence: only the next one (the occurrence is the item, INVENTORY question 3).

```
PUT /api/v1/tasks/{id}/progress
{ "occurrence": "2026-12-02" | null, "state": "planned" | "done" | "skipped",
  "minutesDone": 30, "at": "2026-12-02T09:30:00Z", "version": 7 }
200 { "version": 8, "state": "done" }      409 when version is older and the item changed meanwhile
```

- `done` writes a completion with `source = 'calendar'`; the first app in which the person ticks it off wins, the other follows (scope). A second `done` for the same occurrence changes nothing (idempotent).
- Without todo, calendar keeps planning what it last read (CODE-01).

## 10. Open for the review

1. Is a derived due day (no stored `due_on`) right, or should it be stored for the calendar cursor? Proposal: derived; `version` and `changed_at` on `chore` drive the cursor.
2. The time zone as a person setting of todo, or should the base offer one for every app? (Ask the base chief; calendar has its own.)
3. Median gap over 365 days, or over the last 10 completions?
