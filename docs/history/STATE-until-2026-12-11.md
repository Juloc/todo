# State of the work (chief, 2026-12-04, before the move to the new machine)

## Where todo stands

- Live: **0.6.1** (tag `v0.6.1`, `main`). `dev` holds the 1.0 decisions on top (see the 2026-12-04 block in [DECISIONS.md](DECISIONS.md)).
- Way of working (owner, 2026-12-04): no mini releases; every feature of [SCOPE.md](SCOPE.md) is built on `dev` up to **1.0**; one release at 1.0 with the owner's yes. todo builds on the base's `dev` (base makes one release, 2.0.0).

## Update 2026-12-08 (build agent)

- Base copy synced to **2.0.0-dev.34** (base `dev` head 9db5a68, `base/COMMIT`); `Directory.Packages.props` takes the base's pins (Fido2, NetVips, transitive pinning). No change in `src/Todo` was needed to build.
- Slice 4 (calendar door) merged from `calendar-door`: migration 007, `/api/v1/plannable`, progress PUT, scope `plan`, `/settings/calendar`. The branch's older base copy was dropped in favour of dev.34.
- Tests against a throwaway PostgreSQL 16 (`BASE_TEST_DB`): 262 passed, 0 failed. Not run: `base/tools/check.sh` walkthrough and browser checks (no Docker here).

## Update 2026-12-08 (build agent, reminders and widget)

- Reminders through the hub (migration 008, `Workers/Reminders`, `/settings/reminders`, item switch "No reminder") and the widget "Due today" (`/widgets/today`): see ARCHITECTURE sections 11 and 12 and DECISIONS 2026-12-08. Tests: 270 green against PostgreSQL 16.
- Not checked: browser/Docker (375 px, dark, the frame inside a real desk), `base/tools/check.sh` walkthrough, a real hub receiving a message (only the outbox row is tested).

## Update 2026-12-08 (build agent, the AI)

- Milestone 5 built: sentence to item, steps, area and size, weekly card (ARCHITECTURE section 13, DECISIONS 2026-12-08, migration 009). 317 tests green against PostgreSQL 16 (47 new, with a fake hub).
- Not checked: browser/Docker (375 px, dark, no script), `base/tools/check.sh` walkthrough, a real hub answering (only the fake), what a real model answers to the prompts. Markup is plain; the look follows the new UI rulebook.

## Update 2026-12-08 (build agent, UI rulebook)

- Base synced to **2.0.0-dev.35** (head bd30676). Every page follows UI-01 to UI-29: `/settings` with the areas in the menu, the pill for every save, "All" as an explorer table with search, order and panel (`/items/{id}/panel`), areas and away as tables, the item's actions in one pill. 320 tests green (3 new: `ListViewTests`).
- Not checked: `base/tools/check.sh` (no Docker), the walkthrough's overhang check, the page without script in a browser, Google and AI pages with a real hub; the item form's "Holds" row was changed but looked at only once.

## Update 2026-12-09 (build agent, Today, owner's points)

- Capture row on one line with the syntax in a tooltip, no floating "+", labels on the page's left edge; time of day (migration 010, form, rows, list, door `dueTime`) and repeats/time in the capture line (DE+EN); 374 tests green against PostgreSQL 16. Not checked: `base/tools/check.sh` (no Docker), no-script and light/dark of every page, a real browser's anchor positioning of the tooltip other than Chromium.
- Open for the base: button 52 px vs field 44 px (kit.css 2511 vs 2628); no tooltip part; the explorer table cuts cells with "..." (time is therefore after the title).

## Branches

| Branch | What | State |
|---|---|---|
| `dev` | 1.0 decisions, push through the hub's notify, hub role `adult` | pushed |
| `base-dev-outside` | Slice 1: sync to base dev (1.4.0+), Google onto the base's outside accounts (migration 004, start step `GoogleMove`), stopgap removed, `DayStrip` → base `WeekStrip` | built, 132 tests green; WIP at 7ab042e: `check.sh` not finished (run with `BASE_REPO=<base checkout>`), pictures not looked at; chief review, then merge. Tell base: no remove-client, no revoke on client change. Each installation adds `https://<address>/outside/google/callback` in the Google console. Old Google tables dropped by a migration 005 in a later release. |
| `base-1.2.0` | the old sync to base 1.2.0 | superseded by base 1.3.1 on `dev`; can be deleted |

## The six slices to 1.0

1. **Base dev + Google on the base** (`base-dev-outside`, in progress). Finish, `base/tools/check.sh` green, chief review, merge into `dev`.
2. **Family:** share a private item, give an item to a person, rotation (whoever did it least, away is skipped), numbers per person; roles from the hub (`signin_roles=adult`), local accounts as fallback.
3. **Checklists and projects:** the next step on Today; quick capture in one line (`#area @person` day word); push reminders through the hub's notify (connect scope `notify`).
4. **Calendar:** door `plannable` and `progress` through the base's app connect (scope `plan`), a switch per person; calendar's tasks move to todo (owner's answer Q3/Q4 pending).
5. **Other apps deliver** (notes, renovate, receipts, pantry "buy X") through the connect (scope `deliver`); life reads counts; the Shopping entry opens pantry.
6. **AI:** sentence to item, steps with sizes, area and size proposals, the weekly "what is stuck" card; the tools per the owner's answer to Q1.

## Waiting for the owner (in the JulOS chief's question round of 2026-12-04)

- Q1 AI tools: "Everything" (as he said on 2026-12-02; recommended) / everything but deleting / keep the six of 0.6.1.
- Q3 calendar's tasks: one-time import into todo (recommended) / start empty / keep both a while.
- Q4 calendar's own read-only Google Tasks import: goes (recommended) / stays.

## Next

Finish and review slice 1, then build slice 2 (a Sonnet build agent, brief from the `brief` skill), then 3, 5 and 6; slice 4 with the calendar chat.

## 2026-12-04, evening, on the new PC

- Slice 1 (`base-dev-outside`): full check running; light review running.
- Slice 2 (`family`, from `base-dev-outside`): Sonnet build agent running.
- Base: fixes check.sh on Windows (df, walkthrough with Chrome/Edge) on its dev; adds "remove client" and revoke on client change (todo keeps its stopgap until then); plans `HubNotify` (want=notify, send service, outbox, the person's choice). todo builds a notify stopgap in slice 3, marked for the base, and hands its call shape over.
- Correction: the hub roles are todo's own `admin` and `member` (the base sends the app's roles as `signin_roles`).

## 2026-12-05: slices 1 and 2 merged into dev

- `base-dev-outside` (todo on base dev 1.4.0+, Google on the base's outside accounts, stopgap removed, review fixes) and `family` (sharing, giving, rotation, away, per-person numbers, review fixes) are merged into `dev`. Full check green on `family` with slice 1 in it (walkthrough skipped: no Chromium on this PC; pages not looked at).
- On the owner's budget order (2026-12-05) nothing new starts now. Next, when he says go: slice 3 (checklists, projects, quick capture, push stopgap), 4 (calendar door and import page), 5 (other apps deliver), 6 (AI with the kept history).
- Open: base's check.sh fixes for Windows (df, walkthrough with Chrome/Edge, CR in MANIFEST) come with the next sync; then drop the df wrapper and look at the pictures.
## Handover, 2026-12-05 (PC → Debian; the owner may switch back and forth)

**In `dev` (76070ad and earlier):** slice 1 (todo on base dev, Google on the base's outside accounts), slice 2 (family: share, give, rotation, away, per-person numbers), slice 3 (checklists, projects, quick capture). Each reviewed, fixed and tested (full suite green); the walkthrough never ran on the PC (base's `bash` was WSL's), so **no page has been looked at in a browser since slice 1**.

**`calendar-door` (3fe3dbb, pushed, not merged): slice 4, the plannable door for calendar.**
- Built: migration `007_calendar.sql` (priority, part size, splittable, not before, `imported_from`, the change log and cursor, the person switch `person_plan`), `GET /api/v1/plannable`, `PUT /api/v1/items/{id}/{occurrence|-}/progress`, scope `plan`, `/settings/calendar` (the switch) and the admin import `/settings/calendar/import` (pure `CalendarFile`, staged, step-up, idempotent).
- Review (no auth hole, no leak) and all its fixes are in (165b490, 8f29253).
- Base synced to base dev 8fff168 = 2.0.0-dev.1 (16f62e3), plus two commits of icons on buttons (KIT-03).
- **Not done: the full check after the sync** (the builder was stopped while starting the tests). Next step: run the full check with the walkthrough (see Windows notes), fix what is red, look at the pictures, merge into `dev`, then tell the calendar chat, which builds its side on it. The shape is agreed with calendar (docs/ARCHITECTURE.md section 9 on the branch).

**Next slices after that:** 5 other apps deliver (notes, renovate, receipts, pantry "buy X"; life reads counts; Shopping opens pantry), 6 the AI (all actions as tools, with a kept history, undo/restore, archive instead of delete, a notice to the owner; stopgap for the base's "AI changes" part), push through the hub's notify (stopgap in the shape of the base's coming `HubNotify`). The base's new `/settings/outside` (base dev edeceaa) may replace todo's own Google client page at the next sync; todo keeps its remove-client and revoke-on-change until the base has them.

**Open for the owner:** none blocking. He sees the pages live once they are walked; the look follows the base's kit.

**Windows notes (the owner's PC):**
- Shell: PowerShell; `.sh` scripts with `"C:\Program Files\Git\bin\bash.exe" -lc "..."` (plain `bash` is WSL's).
- Every build or test through `E:/git/agent-rules/tools/heavy.sh <cmd>` (at most two heavy jobs, CPU under 70 %); no `devq`/`nice` rule otherwise. Stop a builder's test runs when stopping the builder.
- Walkthrough: `export WALK_CHROME='C:\Program Files\Google\Chrome\Application\chrome.exe'` (base dev also finds Chrome by itself).
- Git: the global e-mail is private there; the repo config uses `25334456+Juloc@users.noreply.github.com`. `.gitattributes` keeps LF. `.gitignore` names `/data/`, `secret.key`, `install.json`, not `data/` (on Windows that matched `src/Todo/Data/`).
- Before base 2.0.0-dev.1 the check needed a `df` wrapper on Windows; the synced base no longer does.

## Update 2026-12-09 (build agent, Today on a computer)

- Today rebuilt for a computer (A11, C2, C6): grouped table with kind, area, for, time, origin and state in words, side column with week, weekly card and numbers; the row opens the item panel. 374 tests green; screenshots 1440, 1920 light and 375 dark in `design/bilder/todo-ui-rules/`.
- Not built: calendar chip and "planned in calendar" number (no data in todo); Bereich and Herkunft columns show from a table width of 1000 px (Google mark stands after the title below that). Not checked: `base/tools/check.sh` walkthrough, no-script browser pass, light phone.

## Update 2026-12-09 (build agent, todo v2 mockups)

- Built to the owner's mockups: Alle as explorer with bulk pill and panel, Eintrag in two columns, Neu with the kind switcher, settings group Familie (Personen table), German dates. Base **2.0.0-dev.47**; 377 tests green; pictures in `design/bilder/todo-v2-gebaut/`.
- Open: `base/tools/check.sh` (no Docker here), page without script, Heute's richer parts of the mockup (suggestion strip, calendar chips, weekly card layout).

## Update 2026-12-10 (build agent, gaps of the v2 mockups)

- Neu/Edit are the base's own `.sheet` over the list (`/items?new=<kind>`, `/items?edit=<id>`: server-written, no script needed, close = link back; `DialogCard { Over = true }`); the pages `/items/new` and `/{id}/edit` stay (Today, errors). Dates: the page is `lang="de"`; the native date field follows the browser, so pictures are shot with `--lang=de-DE`. D7: tips (i) instead of help lines on Google, Calendar, Reminders, AI. One "KI" area (todo's switches plus the base's three pages as tabs). "Reihum: wer ist dran" card on the Personen page. Right click on a chosen row with 2+ chosen opens the bulk menu. 378 tests green.
- Base gaps told here: no dialog-over-page option in `DialogCard`; the settings menu always lists the foot place ("Einstellungen") as an entry; `AiTabs` has no slot for an app's tab and the base's place "AI" cannot be merged into an app area (todo holds its address with a menu-only place); no bulk menu in `Table`.

## Update 2026-12-10 (base dev.51)

- Base copy synced to **2.0.0-dev.63** (dev.63 decision 463: an app linked through install.json asks no setup code and sends /sign-in to JulOS; dev.51 decision 439; dev.54 pins Microsoft.Bcl.Cryptography 10.0.16, base decision 443, also in our Directory.Packages.props): `DialogCard.Over`, `NotInSettingsMenu`, `AiTab`/`AiTabs.Bar`, `Chip(Count)` with `Chips.ShowLabel`, `MonthSquares`, and shift-click range and right-click menu of a selection in the base's `Table.js`. `OverSheet`, `NumberChips`, `MonthSquares` and `ItemsPage.js` are removed; no stopgap of this list is left.
