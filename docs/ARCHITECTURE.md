# Architecture

How todo is built on **base 1.0**. Written 2026-12-01 by the todo chief; reviewed the same day by the base chief (all points taken in below); the owner said yes to building after the review. What to build and why: [SCOPE.md](SCOPE.md). The rules are cited by number from `base/RULES.md` (1.0); how an app of 1.0 is written: `base/docs/GUIDE.md`. The version for base 0.4 (todo 0.2.x) is in the history of this file; nothing of its code is kept except the pure rule and statistics code and their tests (section 4).

## 1. Shape

The app is called "To-Do" wherever a person reads it; identifiers, addresses, image and cookie names stay `todo`/`Todo`.

A fresh app from `scripts/new-app.sh todo` of base 1.0, laid over this repository on a branch (history, issues, releases and the deploy files stay). One container plus PostgreSQL (OPS-01), two volumes. Pages are C# classes rendered on the server (PAGE-01, PAGE-02); the backend has three layers (SVC-01).

```
src/Todo/
  TodoHost.cs            the definition: id todo, name, accent (blue #2b6cdf), menu, roles admin and member, their permissions
  Data/                  ItemRow, ItemInput (checks itself), Rule, CompletionRow, AreaRow, TodayView, ItemView
  Logic/                 Recurrence (pure), ItemStats (pure), Completions (write rules: settle the due day, trash), Items
  Service/               one class per operation (section 6)
  Pages/                 ListsPages (the one list "Aufgaben"; old addresses redirect), AreasPage, WindowPage, ItemPage, ItemFormPage, LaterPage, AreasPage (section 7)
  Components/            DayStrip, WeekSquares: stopgaps for base, written like base parts; TickRows (rows of Today, on base's TickButton) (section 7)
  Texts/de.txt en.txt    every text, German first
  Migrations/001_items.sql
  Assets/app.css         the accent (one variable, COLOR-01) and the few rules of the stopgaps
tests/Todo.Tests/        Recurrence and ItemStats (pure), owner tests against PostgreSQL, PageBudgetTests
```

The person's time zone and "today" come from base 1.0; todo keeps no zone setting of its own.

## 2. The household and who sees what

- **One installation is one household.** Every person with a role in todo (`admin` or `member`) belongs to it. Only adults (scope).
- **An item is the household's or private.** `item.owner_id` is null for a household item and the person's id for a private one.
- **Who sees an item:** a household item, every person of the household; a private item, its owner and the people it is shared with (`item_share`, milestone 2, the explicit share of DATA-03). The condition is **one SQL fragment in one place** (`Logic/Visible.Item`), used by every read and every write: `SaveItem`, `DeleteItem`, `Complete`, `RemoveCompletion`, `RestoreCompletion` too. A statement that writes a private item also names its owner (DATA-03). Another person's private item is 404 for a read and for every write by a guessed id, and stays unchanged (owner tests in both directions).
- **A line of a checklist and a step of a project is a child** (`item.parent_id`, milestone 3): it has its parent's `owner_id`, no area, and **is seen exactly by who sees its PARENT** (`Visible.Item` asks the parent for a child, never the child's own owner or shares), so a guessed id of a child of another person's private item is "not found" for every read and write. `SaveItem` copies a changed owner to the children. A child is changed only by the line services (`SaveItem`, `DeleteItem`, sharing and assignment find top items only; `Complete` refuses a line); `006_item_parent.sql` indexes `(parent_id, position)`. Test: `ListsTests`.
- **Cross-links:** `SaveItem` checks that the area is visible to the writer, and a household item may only sit in a household area (a private area's name must not show to everyone).
- **Who counts as a person** (2026-12-05): a rotation seat, "next", a sharing list and an assignee count only for a person of the household (`Family.Person`: active, role admin or member); the rows of anybody else stay but are not read. An area shows to a person it is not shared with neither by name nor icon: the item reads join the area only when it is the household's or the reader's own.
- **Household ↔ private** (owner, 2026-12-01): any adult may make a household item private (it then belongs to them and disappears for the others); only the owner may make a private item the household's. **Any adult may delete a household item** with its history, after a confirmation that says how many completions go with it.
- **The administrator** manages accounts. No permission and no statement lets the `admin` role read another person's private items (scope rule 1). Test: `OwnerTests.An_admin_sees_no_private_item_of_another_person`.
- Household items belong to no person, so DATA-03's "every statement names the owner" is met by the visibility condition above. This is written in `docs/DECISIONS.md` and is the first question for the review.

## 3. Tables (milestone 1)

```sql
-- 001_items.sql
create table area (
  id        uuid primary key,
  owner_id  uuid references users (id) on delete cascade,   -- null: a household area
  name      text not null check (length(name) between 1 and 60),
  icon      text not null default 'home',                    -- a name of the base's icon file
  sort      int  not null default 0,
  created_at timestamptz not null default now()
);
create unique index area_name on area (coalesce(owner_id, '00000000-0000-0000-0000-000000000000'), lower(name));

create table item (
  id         uuid primary key,
  owner_id   uuid references users (id) on delete cascade,   -- null: the household's
  area_id    uuid references area (id) on delete set null,
  parent_id  uuid references item (id) on delete cascade,    -- milestone 3: a step of a project, a line of a checklist
  holds      text check (holds in ('checklist', 'project')), -- milestone 3: this item holds others
  position   int,                                            -- milestone 3: order of a project's steps
  title      text not null check (length(title) between 1 and 200),
  note       text not null default '' check (length(note) <= 2000),
  -- when it is due: a rule (it comes back) or a one-off day (or neither: "some time")
  rule_kind  text check (rule_kind in ('after', 'every', 'weekdays')),
  rule_n     smallint check (rule_n between 1 and 365),
  rule_unit  text check (rule_unit in ('day', 'week', 'month')),
  rule_days  smallint check (rule_days between 0 and 127),   -- weekdays as bits, Monday = 1 … Sunday = 64
  starts_on  date,                                           -- first due day; anchor of a rhythm
  due_on     date,                                           -- a one-off item's day
  minutes    smallint check (minutes between 1 and 600),     -- its size, for calendar (optional)
  state      text not null default 'open' check (state in ('open', 'done', 'dropped')),  -- a chore stays open
  paused     boolean not null default false,
  version    int not null default 1,                         -- +1 on every change of the item or its history
  created_by uuid references users (id) on delete set null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  check ((rule_kind is null) or (starts_on is not null and rule_n is not null)),
  check (rule_kind is null or due_on is null),
  check (rule_kind <> 'weekdays' or rule_days > 0)
);
create index item_owner_open on item (owner_id, state) where parent_id is null;

-- every completion: the only source of the numbers (scope rule 2)
create table completion (
  id         uuid primary key,                               -- made by the page: the same post twice makes one
  item_id    uuid not null references item (id) on delete cascade,
  done_by    uuid references users (id) on delete set null,  -- who did it; a deleted account keeps the history
  done_on    date not null,                                  -- the local day of the person who ticked it
  done_at    timestamptz not null,
  entered_at timestamptz not null default now(),
  due_on     date,                                           -- the due day it settled
  source     text not null check (source in ('tap', 'later', 'calendar'))
);
create index completion_item on completion (item_id, done_on desc);

create table completion_trash (                              -- a removed completion waits 10 minutes for its undo
  like completion including all,                             -- copies columns and checks, NOT foreign keys:
  removed_by uuid not null references users (id) on delete cascade,
  removed_at timestamptz not null default now(),
  foreign key (item_id) references item (id) on delete cascade   -- written by hand, so a deleted item takes its trash with it
);
```

- **The due day is derived**, never stored on the item: from the rule, `starts_on` and the newest completion (section 4). Nothing goes stale; time alone never changes a row.
- **A one-off item** is done when ticked (`state = 'done'`, one completion); undo opens it again.
- **Who did it** is on every completion from the start, so the year squares can colour by person in milestone 1 already.
- `holds`, `parent_id` and `position` were there from the start, so the model does not change in milestone 3 (no migration): `holds` is `checklist`, `project` or null; a child has `parent_id` and, for a project, `position` (1, 2, 3 …, written again on every move).
- **Checklist:** its lines have no order or dates; a line's tick is its `state` (`open`/`done`), never a completion; ticking the parent writes the completion. A chore may hold a checklist: when the chore is done its lines open again (`Items.ChoreDoneAsync`).
- **Project:** a task (no rhythm) whose steps are items with their own completions; the project's next step is its first open step by `position` and stands on Today under the project's title (the project is not ticked there); the project is `done` while it has steps and none is open (`Items.ProjectChangedAsync`, no completion of its own), or by hand like any task. Deleting an item deletes its children (FK cascade).
- **Google gets a parent as one task and never its children:** a child made here has no area, and only an item with an area linked to a Google list is eligible (`google_item_changed`). A step that comes from Google (it has a parent there) still comes in as a line.

### Milestone 2, the family (`005_family.sql`, adds only)

```sql
create table item_share    (item_id, user_id, primary key (item_id, user_id));          -- a private item shared with a person; cascades with the item and the account
alter table item add column assignee_id uuid references users (id) on delete set null;   -- given to one person: stands on their Today
create table item_rotation (item_id, user_id, sort int, primary key (item_id, user_id)); -- the people of a rotating chore in their fixed order
create table person_away   (id, user_id, from_on date, to_on date, check (from_on <= to_on));
```

- **People** are the accounts that are active and hold todo's role `admin` or `member` (both adults); `ListPeople` reads them from `users`.
- **An item is given to one person (`assignee_id`) or rotates (`item_rotation`, at least two people), never both.** A private item may be given to, or rotate among, only its owner and the people it is shared with; a household item to any person. A rotation needs a chore (an item with a rule).
- **Who is next in a rotation** (`Logic/Rotation`, pure): among the people of the rotation who are not away on the due day, the one with the fewest completions of that item (all of its history, whoever ticked it counts for who did it); ties go in the fixed order (`sort`); when all are away, the first in order. Anyone may tick the chore. The forecast on Today and Upcoming advances one step per coming occurrence (`Rotation.Sequence`: the first is who is next now, after each the given person counts one more, away people are skipped on their days).
- **Who may do what with a shared private item:** the people it is shared with read it, tick it, remove a completion and edit its fields (title, rhythm, note, size, given to); only the owner deletes it, changes its sharing, or makes it the household's. A person who is not the owner cannot make a private item the household's or take it over. Removing a person's share removes them as assignee and from the rotation of that item, and from nothing else (their completions stay).
- **Household to private** clears the item's assignment (the person gives it again); **private to household** removes its shares (everyone sees it).

### Labels (`011_labels.sql`, adds only)

```sql
create table label      (id, owner_id null references users on delete cascade, name text (1..40), colour smallint (0..9), created_at);  -- unique (owner or household, lower(name))
create table item_label (item_id references item on delete cascade, label_id references label on delete cascade, primary key (item_id, label_id));
```

- **Whose:** `owner_id` null is a household label (every person uses it), else it is private to that person. `colour` is the index of the base's category colours (`cat-0` to `cat-9`).
- **A private label of another person never shows:** every read of an item's labels joins `Visible.Label`, so on a shared item each person sees only the household's labels and their own. Deleting a label or an item removes the links, never the other side.

### Time of day (`010_item_time.sql`, adds only)

`item.due_time time`, null: no time. One optional time per item, the same on every day a chore comes back; the form has the field "Time of day", Today shows it first in a row's second line and sorts a day by it, the list shows it after the title, the item's page and panel beside the day. Calendar reads it as `dueTime` (section 9).

### Delivered items (`012_delivered.sql`, adds only)

```sql
create table delivered (app_id uuid, ref text (1..100), item_id -> item on delete cascade, created_at, primary key (app_id, ref));   -- what an app sent through POST /api/v1/items: a second send of the same ref is the same item
```

### Aufräumen (`020_tidy.sql`, adds only)

```sql
create table tidy_run  (id pk (made by the page), user_id -> users on delete cascade, started_at, last_at);
create table tidy_step (run_id -> tidy_run on delete cascade, act int, item_id -> item on delete cascade, what ('today'|'monday'|'noday'|'done'),
                        due_on, starts_on, not_before, due_time, completion_id, after_version, undone_at, primary key (run_id, act, item_id));
```

A step keeps what the item was before the act and the version the act left it at; no title or note is copied.

### Milestone 4, calendar (`007_calendar.sql`, adds only)

```sql
alter table item add column priority smallint not null default 2 check (priority between 1 and 3);   -- 1 urgent .. 3 later
alter table item add column min_part_minutes smallint, add column splittable boolean not null default false, add column not_before date, add column imported_from text;
create unique index on item (imported_from) where imported_from is not null;                           -- 'calendar:<id>': a second import changes nothing
create table person_plan  (user_id pk, since);                                                         -- the switch "Plan my items in the calendar"; a row means on
create table plan_change  (seq bigint identity, item_id, reset boolean, at timestamptz);               -- the change sequence the cursor reads
create table calendar_import (id, user_id, body text <= 1 MiB, created_at);                            -- the uploaded file while its preview is looked at (one per administrator, a day)
```

- **The change log** is filled by triggers on `item`, `completion`, `item_share` and `area`, so no write path can forget it (like `google_item_changed`). A child's change also logs its parent. A change of an item's owner or parent, and every change of a share, is a `reset` entry: an item may then have left a person without a row of its own, so the reader answers 410. A reader answers 410 for a cursor older than the newest 10,000 entries; the log is trimmed only beyond twice that (every 200th insert), so a valid cursor never has lost a row. The import writes a `reset` entry as its last statement.
- **The cursor** is opaque (`p1:<seq>:<fingerprint of the people who plan>`). It trails the newest change by five seconds and never passes the start of the oldest transaction that is writing (`pg_stat_activity.xact_start` of a backend that holds an id), so a long transaction that had not committed yet is never skipped; what is read twice, calendar writes twice. It expires (410 `cursor_expired`, "read everything") when it is older than the log, when a `reset` lies after it, when the people who plan changed (the fingerprint), or when more than 2000 items changed. A full read of more than 20,000 items (or steps) is refused with 413 `plan.too_many`, never cut.

## 4. The rule and the numbers (pure, carried over from 0.2.1 with their tests)

`Recurrence.Next(rule, startsOn, lastDoneOn?, lastDueOn?)` and `ItemStats.Of(completions, today)` are the tested pure code of 0.2.1 (`Recurrence`, `ChoreStats`), moved into `Logic/` with their tests. Unchanged behaviour:

| Rule | Next due day |
|---|---|
| `after` n days/weeks/months | the newest `done_on` + n·unit; never done: `starts_on` |
| `every` n units from `starts_on` | the first day of the rhythm strictly after the newest `done_on` and `due_on` |
| `weekdays` (bits), every n weeks | the first chosen day strictly after the newest `done_on` and `due_on` |

Nothing is due before `starts_on`; months step from the anchor and clamp to the month's end; an overdue rhythm is due once; a completion stores the due day it settled. Numbers: last done (and by whom), count in 30 days, the usual gap (the median of the last 10 gaps, up to 3 years), the last 52 weeks as squares (done that week, and by whom).

## 5. Permissions

| Permission | admin | member |
|---|---|---|
| `items.read` | yes | yes |
| `items.write` | yes | yes |
| `areas.write` | yes | yes |

Labels add no permission: making, renaming, recolouring and removing a label (the household's or one's own) is `areas.write`, like areas; setting the labels of an item is `items.write`. A private label is changed only by its owner (the statement names `Visible.Label`).

Milestone 2 adds no permission: sharing, giving, rotating and away are `items.write`. The owner-only rules (delete a private item, change its sharing, make it the household's) are not a permission but a condition of the statement, like the visibility.

Seeing is decided by the visibility condition (section 2), not by a role: both roles see exactly the household's items and their own.

## 6. Services (milestone 1)

One class, one operation (SVC-01); each names `items.read` or `items.write`.

| Service | Op | What |
|---|---|---|
| `ReadToday(day?)` | read | **one batch of two statements:** (a) every open visible item with its rule fields, its area and its newest completion (`done_on`, `due_on`, `done_by`, by `distinct on` or a lateral join); (b) the completions of the strip's 7 days. `Logic` then computes the strip counts and the list of the day in memory with `Recurrence.Next`, since the due day is derived and SQL cannot count it. "Today" is the caller's zone from base (`Caller.Zone` via `Zones`), `ManualTime` in tests, never the server clock |
| `ListItems(area?, kind?, after?)` | read | all visible items by title, a page by cursor (LIST-01) |
| `ReadItem(id)` | read | the item, its numbers, the 52 weeks, the newest 20 completions |
| `SaveItem(input)` | write | create or change (version guard on change) |
| `DeleteItem(id, version)` | write | with its history, after a confirmation that says how many completions go with it |
| `Complete(id, completionId, on?)` | write | tick off (today) or enter afterwards (a past day, at most 365 back). `insert … on conflict (id) do nothing`, then the existing row must have the same `item_id` and `done_by`, else `invalid`: a re-used or guessed id never says "done" for nothing and never touches another row |
| `RemoveCompletion(id)` | write | into the trash for 10 minutes |
| `RestoreCompletion(id)` | write | the same row back, for the person who removed it, within 10 minutes |
| `ListAreas`, `SaveArea`, `DeleteArea` | read/write | household areas (any person) and one's own |
| `ListLabels`, `SaveLabel`, `DeleteLabel` | read/write | household labels (`areas.write`) and one's own; a name is unique per owner without regard to case, colour 0 to 9, a name never starts with `@ + # !` |
| `ReadRowExtras(ids, list, words)` | read | one call for a list page: the labels of its rows, when asked the usable labels with counts and the words a capture line may name (the quick-add sheet) |
| `ReadItemLabels(ids)` | read | the labels of some items in one call, for a page of rows: only items the person sees and only labels the person may use (`Labels.OfItems`) |
| `SetItemLabels(item, labels)` | write | the labels of an item the person sees: only labels they may use, and only those are removed, so another person's private label on a shared item stays (and is never shown) |

**Milestone 3 (`Service/Lists.cs`, `items.write`, all `[NoTool]`; the reads gain lines, no new read):**

| Service | Op | What |
|---|---|---|
| `ChangeFact(id, field, value)` | write | one fact (title, note, day, time, repeat) through the one save, with the version just read; an empty value empties it; no tool (`update_item` is the tool's) |
| `AddLine(parent, title)` | write | a line at the end of a checklist or a step at the end of a project; the parent must be visible; one that holds nothing becomes a checklist with its first line (a chore too) and stays one when the last line goes; at most 200; a new step opens a done project |
| `TickLine(line, done)` | write | a line of a checklist ticked or opened (state only); a step is ticked with `Complete` |
| `DeleteLine(line)` | write | a line or a step goes to the bin, with Undo |
| `MoveStep(line, dir)` | write | one place up (-1) or down (1) among the project's steps; the positions are written again |
| `CaptureItem(text)` | write | one line of quick capture (`Logic/Capture`, pure): `#area`, `@label` (several; where no label has the name, the old `@person`), `+person`, `!1` to `!3` (priority, the first counts), a day word, a time (`18:00`, `18 Uhr`, `um 18:30`, `6pm`) and a repeat (`täglich`/`daily`, `jede Woche`, `alle 3 Tage`/`every 3 days`, `monatlich`, `jeden Mo und Do`/`every mon and thu`, `werktags`/`every weekday` (Mo to Fr), `jeden Monat am 1.`/`every month on the 1st` (every month, first day the next such day); mapped onto the item's rule, so it becomes a chore), a size (`30min`, `2h`, `1,5 h`, `90 Minuten`: 1 to 600 minutes) and a part of the day as a time (`morgens` 08:00, `mittags` 12:00, `abends` 18:00); `jeden 2. Montag`/`jeden zweiten Montag`/`every 2nd`, `second` or `other monday` is every 2 weeks from the next such day (3 to 8 weeks as a number); the n-th weekday of a month ("am 2. Montag im Monat") is not a rule (`Data.Rule` cannot hold it) and stays in the title; the rest is the title. The shared piece that turns a parsed line into an item is `CaptureMake` (`Service/CaptureItem.cs`). A time alone means today. With `+person` (or the old `@person`) the item is the household's and given to that person (only a household area counts); without it, private. No day: no due day (it is under All) |
| `CapturePreviewLines(text)` | read | the preview of several lines: per line the same parse and the same item check as the save, with the names of the area, person and labels found; nothing is saved |
| `CaptureLines(text)` | write | one item per line (one per line, empty lines skipped, at most 20 of 400 characters) in ONE transaction through `CaptureMake.InsertAsync`, the insert `CaptureItem` uses; a line that cannot be made saves none (the error names it as `line_N`) |

`ReadToday` gains a fifth statement (the next open step of each visible open project, with the project's title and day, or today when the project has none); `ReadItem` gains a seventh (its lines or steps, at most 200). `SaveItem` takes `holds` (a project needs no rhythm; an item that still has lines cannot stop holding). Pages: the lines or steps card on an item (`Pages/LinePages.cs`, one post address `/items/{id}/lines` with `do`), the capture field on Today and All (`/capture`): one line saves at once; several lines (the sheet's field is a textarea) answer with the preview as a page step (`Pages/CapturePage.cs`, the base's `DialogCard`: the field, "Das wird angelegt" with a row and a cross per line, "N hinzufügen"), also without script; the cross posts `drop=<n>`, the button `do=add`.

**The window (`Pages/TidyPage.cs`, `Components/TidyRow.cs`, `Pages/Tidy.js`):** `TidyRow` is the first row of the column of what is late on the lists (with `items.write`): the key to the window from five overdue tasks on, or, after a run of today, what it tidied, the Google count (a `LiveRegion` on `/tidy/state` and the stream `/api/live/tidy`, which the sync tells after it sent something), "Rückgängig" (`/tidy/undo`, swaps the board) and the small key. `/tidy?from=&way=age|one|ai&run=&act=` is a sheet over the list, without script a page; the way last used is the person's setting `tidy_way`; "one by one" keeps what was passed over in hidden fields, the server keeps nothing for it. The third way `ai` is offered only when `IAiClient.AvailableAsync` says so (else it is `age`): the sentence and "Vorschlag holen" (`do=ask`; the pressed key shows the base's busy state), then groups as `ProposeTidy` proposed (Heute, Montag, Ohne Tag, Erledigt, Weiß nicht): a head with one choice for all, a card for each task with its box, its title (opens the edit window, which offers the steps and leads back) and its own choice, and "Neu vorschlagen"; a failure is one sentence. The script writes the line over the key, lets a group's choice reach the tasks the person has not set, and presses the keys 1 to 4.

**Aufräumen (`Service/Tidy*.cs`):**

| Service | Op | What |
|---|---|---|
| `ReadTidy(one?)` | read, `items.read`, `[NoTool]` | one batch: the reader's overdue open top-level items, as in the column "Überfällig" of `ReadBoard` (not paused, no project and no step), oldest first, at most 500 (`Capped`), each with its block (`Logic/TidyBlocks`: week 1 to 7 days late, month to 31, quarter to 92, older; every repeating one in repeat); the note only for the item asked with `one` |
| `ApplyTidy(run, act, items)` | write, `items.write`, `[Tool]` | one transaction, up to 500 of (item, today / monday / noday / done). `done` is a completion (`Items.TickAsync`), today and monday `ItemDay.MoveAsync`, noday clears day and time. What is gone, not seen, not open, not overdue, or repeating with noday is left alone and counted. The same run and act again changes nothing and answers from the steps. A new run removes the person's runs whose last act was before yesterday. Items for Google make the person's next sync run due at once |
| `UndoTidy(run, act?)` | write, `items.write`, `[Tool]` | the run's own person only; one act or the whole run, newest first, as long as the run exists. An item gets its day, start, "not before" and time back and a completion is taken back, only while its version is the one the act left (after an undone later act: the one that undo made); the rest is left and counted |
| `ReadTidyState` | read, `items.read`, `[NoTool]` | the person's newest run whose last act was today (their zone) with something not taken back: how many items it holds changed, how many of those go to Google, how many still wait in the outbox, how many are refused |

**Milestone 2 (`Service/Family.cs`, all `items.read` or `items.write`):**

| Service | Op | What |
|---|---|---|
| `ListPeople` | read, `[Tool]` | the persons of the household: active accounts with todo's role `admin` or `member` |
| `SaveSharing(item, version, people)` | write, `[NoTool]` | the same rule on its own (`Family.ApplySharingAsync`, which `SaveItem` also uses): sets who a private item is shared with. Owner only (a shared person 403, another person 404, a household item 400; a stale version 409 `item.changed`); the people must be persons; whoever loses the item loses it as assignee and from its rotation |
| `SaveAssignment(item, version, assignee, rotation)` | write, `[NoTool]` | the same on its own (`Family.ApplyAssignmentAsync`): gives the item to one person, or makes it rotate among two or more (their order is the order given; a chore only), or to nobody; a stale version is 409 `item.changed`. Anybody who sees the item; a private item only to its owner and its shared people (400 `invalid` with the field `assignee` or `rota` otherwise) |
| `ListAway` | read, `[Tool]` | the spans that have not ended, with names, and the caller's today |
| `SaveAway(person, from, to)` | write, `[NoTool]` | any adult marks any person away; the span has not ended and is at most a year |
| `DeleteAway(id)` | write, `[NoTool]` | any adult takes a span back |

The three tool-visible reads of milestone 1 change too. `ReadToday` is one batch of four statements (the items, the week's completions, the people of the rotations with their counts, who is away this week): the rows that are another person's turn (given to them, or their turn in a rotation on the day shown) go to `Others`, which the page folds under "For others", and they count neither in the strip nor in "n open". `ReadItem` adds, in the same batch, who it is shared with, the rotation with each person's count and who is away today, and `ItemStats.PerPerson` (the last 30 days and the last 12 months per person). `SaveItem` takes the form's Who part (`ItemInput.ForWhom`) and saves it with the item; it finds the item through `Visible.Item` and locks it: the person it is only shared with may edit its fields but gets 403 for making it the household's, and its owner and area stay; household to private clears the assignment, private to household removes the shares. `DeleteItem` is for the owner of a private item or any adult for a household item (403 for a shared person). The new writes stay `[NoTool]` until the owner decides on the AI's changes.
## 7. Pages (the base's look, Lavender crisp since base 1.1.0)

Every page works without script (PAGE-01, decision D1 of base: script only for live views); a tick and its undo on Today, Eingang, Demnächst and All update the page where it stands through the base's post and swap (`TickButton.SwapParts`, `SwapPart`; the names are in `Components/Swaps.cs`); Todo's own script is `Pages/QuickAdd.js` (the marked words of the capture line, the day and time it reads, a column's "+"). A tick is a form post (base's `TickButton`) that answers with a redirect to `/?day=…#item-<id>` and a hint ("Done · Undo"); each row has the id `item-<id>`, so the browser keeps the place. Budgets: 3 service calls, 3 trips, 100 kB, 30 ms (PERF-01 to PERF-04).

| Page | Address | Calls | What |
|---|---|---|---|
| Heute | `/`, `/?day=2026-12-02` | `ReadBoard` (+ `ReadWeekCard`) | late, today, tomorrow and what was done today, as columns; `?day=` shows that day (due and done) in the same way |
| Eingang | `/inbox` | `ReadBoard` | open items without a day, a rule, an area and a pause; another person's private item never comes (the one visibility condition) |
| Demnächst | `/upcoming` | `ReadBoard` | from tomorrow on, the first seven days each a column; one row per item at its next due day |
| Alle | `/items` | `ReadBoard` | every open item and what was done today |
| Task window | `/items/{id}/window?from=` | `ReadItem`, `ListPeople` | opened by a row as a dialog in the shape of a sheet (`DialogCard.AsSheet`), without script the page itself: Erledigt or "Wieder offen", Verschieben and Löschen above; title and note as `TaskWords` that save themselves through `ChangeFact`; "Schritte" with a field for one more; the facts, and "Alle Angaben" to the item's own page (history, sharing, the full form). A fact or Verschieben opens its choice on the same address (`&pick=`: `CheckList.AtOnce`, one press; `ChangeFact`, `SetAreaOfItems`, `AssignItems`, `SetItemLabels`). Plain words without write right, on a step of a project and on a done item |
| One item | `/items/{id}` | `ReadItem` | B2 chore page: title, how it comes back, late or due; three labelled values (last done, usual gap, last 30 days); a "Who" card (household or private and shared with, given to or the people who take turns with their counts, who is away, who is next); the year as squares with its explanation and a legend per person; "Who did it" (per person, the last 30 days and the last 12 months); the history; Done today, Done earlier |
| New / edit | `/items/new`, `/items/{id}/edit` | `ListAreas`, `ListPeople` (+ `ReadItem`) | one form: title, household or private, area, **the Who part (shared with, given to, takes turns)**, "comes back" (after the last time / a rhythm / weekdays / once), n and unit or weekdays, first day or due day, size, note. A post is one `SaveItem` call: the item, then its sharing, then who it is given to, in one transaction, so nothing is saved that cannot be given |
| Done earlier | `/items/{id}/later` | `ReadItem` | a date (default yesterday) |
| Away | `/settings/away` (person menu) | `ListAway`, `ListPeople` | who is away and until when, a dialog (`/settings/away/new`) to mark a person away, a button to take a span back |
| Areas | `/settings/areas` | `ListAreas` | name and symbol; household or mine |
| Labels | `/settings/labels`, `/settings/labels/new`, `/settings/labels/{id}` | `ListLabels` | the label as its badge (it opens the dialog that renames and recolours), household or mine, how many items; a dialog adds one (the ten colours of the base), a row button removes one (its items stay) |

**The four lists (columns).** One component (`ListsPage`, `Components/Columns.cs`) for all four: the title; the tabs Tag, Bereich and Person (links, `?by=`); the base's `FilterBar` (search; person, area and label, several choices each, all in the address); the AI's week card while there is one; the base's `GroupColumns` (`Fill`: each column scrolls by itself on a computer; dates as `Format.Column`) with a `TaskRow` per row (`TickCell` calm: ring, title, one quiet line, an avatar for another person) and "Erledigt" as the foot. The rows come from `ReadBoard` (one batch, at most 300, `Capped`), the columns from `BoardGroups` (pure): by day (late, today, tomorrow, this week up to Sunday, next week, later, no day; Demnächst its first six days each), by area or by person (the reader first, the household last; a private item stands under its owner). Order: day, time first, priority, then the order in which the items were made; a row does not say what its column says. With search words the title is "Suche"; an empty list is one compact line ("Nichts offen", "Nichts gefunden") without a key. A column's "+" opens the quick-add sheet with its day, area or person (without script the form of a new item); a row opens the task window. The page's action is "Neue Aufgabe" (the base's `ActionBar`), then "Mit KI hinzufügen" on Heute. The sheet "Neue Aufgabe" (`Components/QuickAdd.cs`; a column's "+" adds the column's name to its title) has one growing line with its send key and the base's `WhenPick` under it: what the line says fills it, a choice by hand wins and is posted as `day` and `time`; several lines hide it, each line is read for itself. The menu counts (all four lists, quiet, the open rows without search and filters; Heute counts late and today) are counted by `ReadBoard` and come from `TodoBadges`.

**The look is the base's** (owner, 2026-12-02: "Keep it"): todo was first built in its own look B2 on base 1.0; since base 1.0.2 (B2 for all apps) and 1.1.0 (Lavender crisp) todo follows the base's look and has no look of its own. What todo adds is two parts the base does not have, written like base parts (CODE-07): `Components/<Name>/` with a struct per entry, text keys instead of strings, no LINQ on the write path, no `style` attribute, styles with tokens only.
- **DayStrip:** n days, each a link with dots for what is due, today ringed and the shown day in the look of a main button (a soft tint, an accent line, a glow). Stays a stopgap; base makes it general (calendar can use it too).
- **WeekSquares:** 52 weeks, up to 3 person tones from tokens, a legend, a sentence for screen readers. Stays a stopgap.
- **Rows of Today** (`TickRows`) use the base's `TickButton` (since 1.0.2: label values naming the row, a done action that takes a completion back, a static `Write` for rows), the dates use `h.ShortDate` (1.0.2), and the "+" is the first primary action of the page's top-level `ActionBar`, which base 1.1.0 folds into the floating pill on a phone.
- **Done · Undo:** the base's hint action can be a post (`HintAction.Post`): "Undo" is one button in the toast with the session's token, posting `/completions/{id}/remove` or `/restore` (the owner: the button is the confirmation). `TickInPlace.js` posts it in the background too; without script it is the plain form post.
Colours only from tokens and the accent (COLOR-01); the person tones differ in lightness, not only in hue. A menu badge (a quiet count) comes from memory (`IMenuBadges`), never from the database. Text keys never clash with base's keys (the start stops otherwise).

## 8. Later milestones (sketch)

- **2, the family:** built, see sections 2, 3 (tables and rules), 6 (services) and 7 (pages). Roles per app come from the hub (the base sends the app's roles, `admin` and `member`).
- **3, checklists and projects:** built (sections 2, 3 and 6); quick capture is built, the pushes are not. Push reminders only when the hub offers notify to apps; until then the calendar block.
- **4, calendar:** built (todo's side): the door of section 9, the person's switch, the planning fields of an item, and the one-time import of calendar 0.2.0's tasks. Calendar connects through the base's app-to-app connect with the scope `plan`; the order of the switch day is in [DEPLOY.md](DEPLOY.md).
- **5, the AI:** built, see section 13.
- **6, everything comes in:** the door `/api/v1/items` for other apps with `app_key` (`can`: `deliver`); Google Tasks both ways (`tasks`), each person's own connection ([GOOGLE-SYNC.md](GOOGLE-SYNC.md); the tables are in `Migrations/002_google.sql`, the code in `Integrations/`, `Workers/` and `Service/Google/`); pantry owns the shopping list (a menu entry that opens pantry; pantry may deliver "buy X"); life reads counts of what was done per area and day, no titles unless allowed.

## 9. The interface for calendar (milestone 4; agreed with the calendar chat on 2026-11-27, 2026-11-29 and 2026-12-04)

A door of its own (SEC-07), `PlanDoor`, under `/api/v1`. Calendar is an app connected through the base's app-to-app connect (CONTRACT-03) with the scope `plan`, which todo declares once in `TodoHost` (`ConnectOptions.Scopes`, its text `connect.scope.plan`); the base keeps the key sealed, counts wrong keys per address and stops a taken-back key at once. The services carry `[ServiceEndpoint]` in the area `Door`.

- **The person is never the key's.** Every call is about people named by the hub's `sub`. Todo answers only for a person who signs in through the hub (`users.hub_sub`), is a person of the household (`Family.Person`) and has the switch **Plan my items in the calendar** on (Settings, Calendar, `/settings/calendar`; off for everybody until they turn it on; a row in `person_plan`). A local account is never matched. There is no registration call: the switch is the registration.
- `GET /api/v1/plannable?since=<cursor>` (`ReadPlannable`): for each such person, their open items as they see them (`Visible.ItemFor`, the same fragment as the pages: the household's, their own private ones, the ones shared with them), and the next open step of each open project. Each item: `id`, `occurrence` (the due day of a chore's open occurrence, else `-`), `version`, `title`, `project`, `area` (a private area of another person never shows), `minutes`, `minPartMinutes`, `splittable`, `dueOn` (derived for a chore), `dueTime` (`HH:mm`, additive and optional, left out when the person gave none), `notBefore`, `priority`, `state`. **Never a note.** Without `since` it is a full read (`full: true`); with a cursor only what changed, with `gone` for ids that no longer exist, and `state` other than `open` meaning stop planning it. `410 cursor_expired` means read everything (section 3, the cursor).
- `PUT /api/v1/items/{id}/{occurrence|-}/progress` (`ReportProgress`) with `{sub, state, at, start?, end?}`: `planned`, `done`, `skipped` or `undone`. `done` writes a completion with `source = 'calendar'` by that person through the same rules as the tick (`Items.AddCompletionAsync`, one place with `Complete`); it is idempotent and the first app to tick wins (a done task, or a chore occurrence that is settled already, answers `changed: false`). `planned` and `skipped` are covered below (the slot). An item the person does not see, however the id was guessed, is 404; a switch that is off, a local account and an unknown `sub` are all 403 `plan.off`; a chore occurrence that is not the open one is 400 `occurrence.unknown`; a project, a dropped or paused item and a checklist line cannot be reported (`item.not_plannable`, `item.closed`, `item.paused`), nor a step whose project is closed or paused or that is not the next one (409 `item.closed`, `item.paused`, `item.waiting`). A report for a day before today (`at`) is an entry afterwards: settled as the history stood before that day, like the page's own.
  - **The slot (migration 018, `plan_slot`).** One row per item, occurrence (the same word as in the address: a chore's due day, `-` for a task and a step) and person: `start_at`, `end_at` (timestamptz, `end > start`, at most 24 hours), `updated_at`; gone with the item and with the person. `planned` with `start` and `end` stores it or replaces it (for an open, not paused item and, for a chore, its open occurrence; a project is 400 `item.not_plannable`). The same span again answers `changed: false` and writes nothing. Checks (400, the field in `fields`): both ends together, `end` after `start`, at most 24 hours, `start` within a year back and two years ahead. `planned` without a span and `skipped` clear it (`changed` says whether a row was there).
  - **When the slot clears.** In the transaction of the change, by two triggers of migration 018 (`plan_slot_item_changed`, `plan_slot_completion_added`; one place, whatever page, tool, import or door made the change): the item becomes done or dropped, goes to the bin (its steps' slots with it), or gets a new due day or rule (`due_on`, `starts_on`, `rule_*`); a completion is added (a task's slot, and the slot of the chore occurrence it settles). A title, a priority or a time of day leave it.
  - **`undone`.** Takes back exactly the completion calendar's `done` wrote for that person and occurrence (source `calendar`, the same `done_by`; for a chore the same `due_on`), only while it is the newest completion of the item: a newer one (a tick of the page, another day) is 409 `item.changed`. The completion goes to `completion_trash` through the one removal (`Items.TakeCompletionAsync`, shared with the tool `remove_completion`), a one-off item opens again; the answer is `{state: "open", changed: true}`. With none of calendar's own to take back (never ticked, a tick of the page, a tick of another person) it is `{state, changed: false}` and nothing is touched. The person rules are those of `done`: 403 `plan.off`, 404 for an item the person does not see.
  - **Shown in todo.** To the person whose slot it is, never to another: a meta part "im Kalender" with the calendar icon on the rows of Heute, Eingang, Demnächst and Alle (the time alone for today, else the short day and the time; read in the page's one `ReadRowExtras` trip), a fact "Im Kalender" on the item page (`Mi 23.12. 09:00-10:30`) and `plannedSlot {start, end}` in the tool `read_item`. A slot of a done or dropped item is not shown.
- `POST /api/v1/items` (`CreateFromCalendar`) with `{sub, ref, title, dueOn?, dueTime?, minutes?, note?}` ("send as task", slice F of `PLAN-daily-use.md`): calendar sends a task into one person's Eingang. The person is found like for progress (hub `sub`, a person of the household, the switch on), but a switch that is off, a local account and an unknown `sub` are all a plain 404. The item is made by the one insert of items (`Items.InsertAsync`): private to that person (owner and maker), no area, a one-off task, so it has no day unless `dueOn` is given and otherwise lands in the Eingang; the change log picks it up like any new item. Checks (400 with the field's name in `fields`): `title` 1 to 200 after trimming, `ref` 1 to 100, `sub` 1 to 200, `dueOn` `yyyy-MM-dd`, `dueTime` `HH:mm`, `minutes` 1 to 600 (the item's own limit), `note` up to 2000. It is idempotent by (the calling app, `ref`): table `delivered` (`012_delivered.sql`, primary key `(app_id, ref)`, `item_id` cascades) maps them to the item; the app is the connected app whose key passed the door (its row in the base's `connected_apps`, one per origin), never a value of the body. A repeat answers the same `{id, version}` and changes nothing, whatever title it carries; a repeat for another person's `sub` is 409 `ref.taken` and shows nothing. Two equal calls at once take one advisory lock per (app, ref), so one makes the item and the other finds it. The answer is `{id, version, created}`: the base's door answers 200 for every success, so `created` (true for the call that made the item) tells the first call from a repeat instead of 201 and 200.
- **No door for mail (the owner, 2026-12-19):** a scope `deliver` for mail was built in 0.7.5-dev.3 and taken out in 0.7.5-dev.4. The central AI reads the mail and makes the task with the tool `todo_add_item`, so a second path would be built twice (C-14). `/api/v1` stays calendar's alone.
- Without todo, calendar keeps planning what it last read.
- **The one-time import** of calendar 0.2.0's tasks is an administrator's page (`/settings/calendar/import`, `[NoTool]`, step-up): upload the JSON file of calendar's export (version 1, at most 1 MiB, strict UTF-8), a preview with counts per calendar person, a choice of the todo person each one goes to (or skip), then one transaction. `CalendarFile` (pure) reads and checks the file; `StageCalendarImport`, `ReadCalendarImport` and `RunCalendarImport` are the services. Each task becomes a private item of the mapped person (areas by name, private; an area of the same name is used), a done task has one completion with source `calendar` at its `doneAt`, a dropped task is skipped, and `imported_from = 'calendar:<id>'` makes a second import change nothing.

## 10. Decided in the review (base chief, 2026-12-01)

1. **Household items and DATA-03:** the visibility condition is the right reading; one fragment in one place, used by every read and write, tested in both directions (section 2).
2. **The stopgaps:** base takes them after the owner has seen its draft (section 7); since 1.0.2 TickButton and the short date are the base's, two stopgaps remain (DayStrip, WeekSquares).
3. **Today's budget:** one service call with one batch of two statements is 2 trips (the session with the shell, then the batch). With the 10,000 seeded rows of `PageBudgetTests`, look at the walkthrough's server time for Today; over 30 ms, cap the open items read or declare `[Budget]` with a reason.
4. Completion ids are checked after `on conflict do nothing`; the trash has its foreign key by hand; no script for the scroll position.

## 11. Reminders through the hub (milestone 3; CONTRACT-04)

- The app says `SendsHubMessages = true`; a message is queued with the base's `HubMessages.QueueAsync` inside the transaction that also writes its row of `reminder_sent` (migration 008). That row (person, item, kind, occurrence) is the "once": a restart, a second round or a second instance sends nothing twice. The audience is the person's hub `sub` (`users.hub_sub`); a local account gets nothing. Quiet hours, limits and the person's own choice at the hub are the hub's (decision of 2026-12-04).
- `Workers/Reminders/ReminderRound` runs every minute (`ReminderWorker`; a test calls `RunAsync(now)`). For each person with a `sub` and reminders on (`person_reminder`: no row = on, 07:30; the minute is read in the person's own zone, `Zones.Of`: their choice, else their device's, else the installation's) it reads Today exactly as the page does (`ReadToday.LoadAsync`, the one visibility condition) and `ReminderRules.Pick` (pure) chooses: kind `due` = an open row of the person's Today that is due today (never a late one) from their time on, occurrence = the day; kind `turn` = a rotating chore somebody else ticked within 36 hours and whose next turn is now the person's, occurrence = the day of that tick, no waiting for the time. Kind `time` = an item of today with a time of day, from that minute on for 15 minutes, whatever the person's reminder time is; its row also holds the minute, so a task moved to a later time reminds again (migration 024). An item with `item.no_reminder` (a switch in its form, under "More") sends none of them. At most 20 per person per round; `reminder_sent` rows older than 30 days are deleted.
- The text of a message is the item's title and one fixed line (`rem.due.body`, `rem.turn.body`, `rem.time.body`) in the default language (the hub keeps one text per message); the address is `/items/<id>`; the dedupe key is kind, item and occurrence.
- The person's choice is `/settings/reminders` (menu only), services `ReadReminderChoice` and `SaveReminderChoice` (both the person's own row).
- Limits: a turn is noticed only for chores that are due within the week Today reads; the day of a reminder is the person's own.

## 12. The widget "Due today" (milestone 3; SHELL-04)

- A `Widget` part at `/widgets/today` (`Pages/TodayWidget.cs`), declared in `BaseAppOptions.Widgets` (id `today`, sizes 1x1, 2x1, 2x2, permission `items.read`), so `/api/about` lists it (no permission in it) and a hub desk frames it.
- One service call, the page's own `ReadToday`: the person's open rows of today (late first), so what the person may not see (Logic `Visible`) and what is another person's turn never appears. Small (2x2 cells, preset `1x1`): the number and the next one; medium (4x2, `2x1`): three rows with a tick; large (4x4, `2x2`): six rows and how many are late. The desk asks for the word and the cells (`?size=2x1&cells=4x2`), and so does the way back after a tick. Nothing to do shows "0, nothing due today".
- A tick is the page's own post to `/items/<id>/done` with a fresh completion id and `next` leading back to the widget, so it settles exactly like a tick on Today and needs no script. A person without `items.write` sees the rows without a tick.

## 13. The AI (milestone 5; AI-01, scope rule 5)

- **One door, the base's.** `Integrations/Ai/AiClient.cs`: `IAiClient` (`AvailableAsync`, `AskAsync`) is a thin seam over the base's `HubAi` (the real one forwards every call; a test registers its own first, `TryAddSingleton`). The person's switch, the daily limit, the cap and the hub's errors (`ai_off`, `ai_limit`, `ai_used_up`, `ai_unavailable`, `ai_failed`) are the base's and the hub's; todo counts nothing. Purposes (the log says only these): `todo.item`, `todo.steps`, `todo.fill`, `todo.week`, `todo.tidy`.
- **Layers.** `Logic/Ai/`: `AiPrompts` (fixed system texts; the person's words and data go as ONE JSON object, so a title that says "ignore the above" is a string field), `AiAnswers` (strict reading: one JSON object, depth 6, 8000 characters, a fence of backticks is taken off, nothing else is forgiven; every member typed and ranged, no control character, an area only when it is one the person may use, a day not before today; anything else is `ai_bad_answer`), `WeekCandidates` (pure picking). `Data/Ai/Records.cs`. `Service/Ai/`: `ReadAiChoice`, `SaveAiChoice`, `ReadWeekCard` (reads), `ProposeItem`, `ProposeSteps`, `ProposeFill` (Execute: they read through their own scope and call the hub, outside any transaction), `TakeOverSteps`, `ApplyFill`, `ActOnWeekCard` (writes). All `[NoTool]`: the AI proposes to a person on a page; a model has `add_item`.
- **"Aufräumen" (`Service/Ai/AiTidy.cs`).** `ProposeTidy(run, ask, language)` (Execute, `items.write`, `[NoTool]`) sends the overdue items of `ReadTidy` in calls of at most 80, oldest first, numbered from 1 in each: title, the day, the area's name, the labels' names and `repeats`; never a note, an id or a person (`TidyAiTests` holds the exact text). Today and the language of the reasons stand in the system text. The answer is `{"items":[{"n","do","why"}]}`, read by `AiAnswers.Tidy` (up to 24000 characters): `do` is today, monday, noday, done or unsure; an unknown number is dropped, a missing one, an unknown word and noday for a repeating item are unsure; `why` is one line of at most 40 characters. The items of a failed call are unsure; when every call failed the error is answered. The proposal is kept in `TidyProposals` (memory, per person and run, 30 minutes, at most 100), never in the database or a log. Only the base's AI switch governs it: todo's two switches are about other features.
- **Never silently missing.** No hub: no key of the AI anywhere. A hub, but the person's switch (`ai.enabled`) is off: the keys are there ("Aufräumen", `/ai/new`, `steps-ai`, `fill-ai`) and lead to `AiBits.TurnOn`: what this help sends, what else the switch covers, and one key (`on`) that sets the person's own switch and goes on at once. Nothing is sent before that press.
- **Every change is a proposal.** Asking saves nothing. The proposal page is a form whose fields hold the proposal; "Take over" posts what is in the fields, and that is what is saved: a sentence by `SaveItem` (the same fields and checks as the form of a new item, `ItemForm.Read`), steps by `TakeOverSteps` (only the ticked ones, in order, each through `Lines.AddAsync`, the one insert of a line or step, now shared with `AddLine`; a task that holds nothing becomes a project), area and size by `ApplyFill` (only where the item still has none; an area only the owner chooses, a household item only in a household area). Pages: `/ai/new` (a sentence), `/items/{id}/steps-ai`, `/items/{id}/fill-ai` (`?auto=1` asks at once: the form of a new item leads there when it was saved without an area or a size and the person's switch is on), `/settings/ai-todo` (the two switches), `/ai/week/{entry}` (post only).
- **What the AI is shown.** Only what the asking person may see: the areas through `Visible.Area`, an item through `Visible.Item` (another person's private item is "not found" before anything is built), the weekly candidates through `Visible.Item` and `Visible.ItemRemovable` (the household's items and the person's own, never one only shared with them, because the card can archive; the archive act checks the same in its SQL). A prompt holds no id of the database, no name of a person.
- **Hidden without an AI.** `ReadWeekCard` and `ReadAiChoice` say whether a hub is set up and the person switched the AI on (the same two reads as the base's `ReadAiState`); Today, the item page and the form of a new item show or follow an entry point only then. The proposal pages say it in a note with a link to the base's AI settings instead of failing. Todo works as before without any of it.
- **The weekly card** (migration 009): `person_ai` (the two switches, no row = both on), `ai_week_card` (one row per person and Monday: the key that makes it once), `ai_week_entry` (what it points at, `reason` late or lying, `days`, the AI's `hint`, `state` open, today, later, dropped). `Workers/Ai/WeekCardRound` (a worker every 30 minutes; a test calls `RunAsync(now)`) makes it for each person who has not switched it off, has none this week, and for whom the AI can be used: the picking is plain (`WeekCandidates`: a task two weeks past its day, or four weeks open with no day and untouched; a chore late by two weeks and by more than its own gap; the most days first, at most five; not paused, not given to somebody else, not rotating), the AI is asked once for one sentence per line (the answer names a line by its number), and the card and its lines are written in one transaction. A failed call does not stop the card (it is stored without sentences); only `ai_off` and `ai_limit`, where nothing went to the hub, leave it for the next round. Today shows the open lines of this week (and an archived one with "Put back", also after its week until it is put back) through `ReadWeekCard`; a button is a post to `/ai/week/{id}` that edits the item itself (`ActOnWeekCard`: today, in a week, archive = state `dropped`, put back).
- Limits: the week and the day of the round are the installation's zone (as the reminders); a task is "lying" by `updated_at`, which also moves on a Google sync write; skipped again and again is read as late again and again (todo keeps no "skipped" act of its own).

**The bin of items (night 12 Dec, base decision 484).** `item.deleted_at timestamptz` (null: live; partial index `item_bin`). `Visible.Item` says `deleted_at is null` (and a child is seen only through a parent that is not in the bin), so every read and write that names the visibility ignores a deleted item; `Visible.ItemInBin` is the same rule without that check and only `ItemBin` (Service/ItemBin.cs) uses it to restore. Delete and restore are the app's own two updates (they check the household's `owner_id`, not `user_id`: stopgap for base, Bin for shared rows); `AddBinPurge("item")` removes what is older than 30 days. The Google trigger `google_item_changed` counts an item in the bin as not eligible, so its task is deleted at Google and made anew when the item comes back.

## 14. The AI's tools (the plan's table "MCP"; TOOL-01 to TOOL-06)

A service is a tool for the owner's AI only with `[Tool]`; its name is its class name in snake case, and `Texts/tools.en.txt` has one line for it and one for each argument (`tool.argument`). `Main = true` marks the ten the model sees first: `read_today`, `list_items`, `read_item`, `list_areas`, `add_item`, `capture_item`, `update_item`, `complete`, `move_items` . A tool runs as the one person of the token and goes through the same visibility fragment as the page (`Logic/Visible`), so another person's private item is never read, changed or ticked. Danger is routine for the writes that can be taken back, `dangerous` for what deletes or takes away (the owner said yes on 2026-12-22): such a tool is never freed, it always asks, and the catalog says `destructiveHint`.
- **Reads** (all `Op.Read`, so the catalog says `readOnlyHint`): `read_today`, `list_items` (filters: `words` in title or note, `area`, `label`, `person`, `priority`, `kind`), `read_item` (with labels, steps or lines; `plannedSlot` is the caller's own slot from calendar, `{start, end}`, or null), `list_areas`, `list_people`, `list_away`, `read_inbox`, `read_upcoming`, `list_labels`, `read_rotations`, `list_bin` (top-level items of the person's own or the household's key, with the day each goes for good), `read_week_card` (the service `ReadWeekCard`, once `ReadAiToday`), `read_settings` (`ReadSettings` composes the four reads of the settings page by their own `ReadAsync`; no second statement).
- **Services that stay no tools:** the pages' own reads that `read_settings` composes (`ReadReminderChoice`, `ReadAiChoice`, `ReadPlanSwitch`, `ReadGoogleCard`).
- **Undo** (base's `Undo = typeof(...)`, run by the person on "what my AI did", checked at start: a routine tool that gives an id; the undo takes that one id): `add_item` and `capture_item` are undone by `undo_add_item` (the item goes to the bin; it works only for an item a recorded AI call made and whose Undo the person pressed, so called alone it finds nothing), `complete` by `remove_completion` (its answer's `id` is the completion), `remove_completion` by `restore_completion`. `DeleteItem` cannot be the undo of `add_item`: it takes the version too, and a dangerous tool never names an undo (base: only a routine tool does).
- **Routine writes**: `add_item` (title, note, day, time, repeat, area, labels, priority, size, `personId`; the same `ItemInput.Check` and the same insert as the form, labels by the form's `Labels.SetAsync`), `capture_item`, `update_item` (only named fields change; the version read last is required; one save for the form and the tool: `Items.SaveAsync`; the history keeps the item before and after, and `undo_update_item` puts the old values back unless the item changed again), `add_line`, `tick_line`, `move_step`, `restore_items`, `complete_items`, `move_items`, `set_area_of_items` (the bulk services, once `Bulk*`; the bulk input has the arguments `ids`, `target`, `day`, of which each tool uses its own), `act_on_week_card` (once `WeekCardAct`), `save_reminder_choice`, `save_ai_choice`, `sync_google_now`, `refresh_google_lists`, `restore_sync_removal`. No Undo is named where base's contract cannot carry it (it takes one id of the call): `tick_line`, `move_step`, the bulk tools, `act_on_week_card`, the two saves.
- **Google lists**: every writing tool derives from `ToolWrite`, the one place that refuses a change in a linked Google list the person has not opened, and every delete at Google; `write_google_item` and `take_out_of_google` ask the person instead (docs/GOOGLE-SYNC.md, section 10).
- **What a tool says about itself**: every writing tool answers `GoesOut` (`true` only for `link_google_list`, `write_google_item`, `take_out_of_google` and `save_ai_choice` (it would let the AI open itself up again); `false` for the others is honest because `ToolWrite` holds them inside, or to lists the person opened). `ForeignText` is on every read that answers titles or notes, and on `read_settings` (titles from Google). `ToolDangerTests` holds both lists.
- **Main tools** (ten): `read_today`, `list_items`, `read_item`, `list_areas`, `add_item`, `capture_item`, `update_item`, `complete`, `move_items`, `delete_item`.
- **Dangerous** (`Danger.Dangerous`): `delete_item` (main), `delete_items` (once `BulkDelete`), `delete_line`, `delete_area`, `delete_label`, `delete_away`. Base lets only a routine tool name an `Undo`, so none of these does: an item goes to Todo's own bin for 30 days and `restore_items` (routine) brings it back; an area, a label or an away span is not kept.
- **More routine writes**: `save_area`, `save_label`, `set_item_labels`, `save_away` (Undo `delete_away`), `assign_items` (once `BulkAssign`; `SaveAssignment` stays the page's service), `link_google_list`, `unlink_google_list`, `unshare_item` (new: takes people away from a private item, owner only, never adds one), `add_line` (Undo `delete_line`).
- **Still no tools** (the person's own): `SaveSharing` (giving rights), `FinishGoogle`, `DisconnectGoogle`, `SaveGoogleClient`, `RemoveGoogleClient`, `SavePlanSwitch`, the calendar import.
- **Review fixes (2026-12-22).** `remove_completion` and `link_google_list` are dangerous (history is deleted; a whole area goes to Google), so neither names an Undo (base: routine only) and `complete` still names `remove_completion` as its Undo. A recorded `complete` with a completion id that exists is 409 `completion.exists`. An undo service accepts only a change that base marked undone in its own transaction (`xmin` is the current transaction): a press is used up once, and `undo_add_item` also refuses an item whose version moved since the call. `update_item` with an area for an item the person is only shared with is 403 `item.owner_only`.

## The one list and the areas (0.7.5)

Every act of a page of the board stands in its one `ActionBar` (`BoardPage.Acts`), never in the head or in the board; "Bereiche" writes only the acts of the open tab. A tab is a plain link: no page changes itself by script, except for a tick or a star that puts the board in place anew (`Swap.js`; `p/Board.js` keeps where it was scrolled to). `Components/OneList` draws overdue, today, tomorrow, the rest of this calendar week, later and "without a day" from one `ReadBoard`; every open row falls into exactly one group. From 900 px the groups are columns that scroll for themselves (at least 190 px, so five fit at 1440; in a tab of an area or a person they share the width, at most 640 px each), below one list that opens at today (`scroll-initial-target`). Only that list is turned round above today; in a tab the youngest overdue stands on top. What a page shows depends on the width alone, never on the device headers (`app.css`): below 900 px the top bar holds search, new, the bell and the profile, "Aufräumen" stands with what is overdue and the keys of the areas at the end of the surface. The navigation has List `/`, Areas `/areas` and People `/persons` (`/people` is the base's page of the accounts; `Components/FamilySize` hides it while there is one person). Areas and people are tabs over the same board (`Components/TabbedBoard`); "Alle" of the areas has a column per area. Opening the app leads to the view used last, one for a computer and one for a phone (`Components/LastView`; a phone by `Sec-CH-UA-Mobile` or "Mobi" in the User-Agent). A resting area (`area.resting`) is left out by ONE condition, `ItemSql.Awake`, named by every statement that lists or counts open items; a search and the opened area still show it. The weekly card is gone (its tables stay, migrations only add).

What is done is the filter "Status" of the lists (`?show=done` on `/`, `/areas` and `/persons`, `ReadDone`, `Components/DoneList`): in the place of the open tasks everything done that the reader may see, by day, 50 at a time by a cursor (`after`), filtered in the database by search, area, person (who did it), label and the star; a tab filters it too. A list itself shows only what is open. `/done` redirects there. Each row is a swap part of its own that may go, so a taken-back row leaves without the loaded rows being put anew. Below 900 px the search key of the top bar opens one panel with the search and all filters (app.css, `Board.js`).
