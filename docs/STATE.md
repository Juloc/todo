# State of the work (To-Do chief, 2026-12-13)

Short hand-over page. The older state is in [history/STATE-until-2026-12-11.md](history/STATE-until-2026-12-11.md).

## Now (2026-12-28, branch `feat/one-window`, not merged)

- **One window for a new and a changed task** (docs/DECISIONS.md, 2026-12-28), on base v2.0.1-dev.158. **Open:** the owner looks before the merge; what the kit lacks is listed in the decision.

## Now (2026-12-28, branch `feat/window-round`, not pushed)

- **The task's window round** (docs/DECISIONS.md, 2026-12-28): complete form in the window, one repeat sheet, area and label picker, star, bulk move on the calendar, the item page gone, reminders on the minute. **Open:** the two stopgaps in `app.css` and the two wishes for base.

## Now (2026-12-28, branch `feat/clock`, not pushed)

- **Clock and calendar** for "Fällig", "Uhrzeit" and "Verschieben" in the task's window, the clock in "Alle Angaben" and "Neue Aufgabe"; the phone's search is one big field, the panel and the app's own top bar CSS are gone. On the base of its `feat/clock` (not tagged): tag it and sync again before a release. **Open:** on a phone a chosen filter is not seen as a chip.

## Now (2026-12-28, branch `feat/board`, not pushed)

- **List, areas and people as a board**, checked at 390 to 2560 px. **Open in the base:** `print.css` arrives after the first paint, Chrome then applies the late optional font after all and a line wraps anew (a jump of one line on a slow first visit); the base's filter bar cannot leave its key out of a phone's top bar, so `app.css` hides it.

## Now (2026-12-24, branch `feat/like-draft`, not merged)

- **To-Do as the approved draft**: services and lists, then the task window, the choices, the sheet "Neue Aufgabe" and the lists. On the base of `feat/board-fill` (not tagged): tag it and sync again before a release.

## Now (2026-12-27, branch `feat/one-list`, not merged)

- **One list and "Bereiche"** as the approved draft; the columns, Inbox, Upcoming, All and the weekly card are gone. Migration 021 (`area.color`, `area.resting`).

## Earlier: Now (2026-12-24, branch `feat/columns`, not merged)

- **The lists as columns** (approved draft, layout B): `ReadBoard`, `BoardGroups`, `Components/Columns.cs`, `Pages/ListsPages.cs`, the task window (`Pages/WindowPage.cs`), day and time beside the capture line. Uses the base's `GroupColumns`, `TaskRow`, `TickCell.Mark/Calm`, `WhenPick` from `feat/group-columns` (not tagged; base copy taken with `--head`): tag base and sync again before a release.

## Before (2026-12-23, branch `claude/focused-tesla-6ne80o`, started from `feat/new-look`)

- **Second round of the look: done.** The ui guard is green (21 lines of its list are gone), one way to add per page, settings that save at once, less text. Looked at in 375, 820, 1440 and 2560 px, light and dark.
- **Base dev.79** from `dev` is merged in. **Next:** the last checks and the report.
- **"AI may write here" per Google list: done** (migration 019, docs/GOOGLE-SYNC.md section 10), with the two tools that ask.
- **Every tool says whether it goes out and whether it answers foreign text: done.**
- **A second look by someone who built nothing: its points are fixed** (cursor in the title, "Discard changes?", icons in every row on a computer, the calendar's time as a tag, several pasted lines with a preview, "No day" in the form, the Google page's buttons in its bar). **Left for base:** dots in the week strip, endless scrolling, the word "Filter" on a phone.
- **Cloud session:** .NET, Docker and Chromium work there; the GitHub workflow is started by hand with `gh api`.

## Where To-Do stands

- `main` = **0.7.3** (tag `v0.7.3`, GitHub Release, built on base 2.0.0-dev.74, first fully green check). 0.7.0 to 0.7.3 were released in the night of 12 to 13 December under the owner's night order. Not live: the owner installs from the store ("Vergessen" on the old todo stack first). Development moved to Debian in WSL on 13 December.
- `dev` is on **base 2.0.1-dev.10**. Since 0.7.3: the bundle of 13 Dec (the review's confirmed faults, two of them security, eight of the owner's nine choices), the bin on base's owner key (migration 015), choice (1) (a deleted project step goes to the bin with Undo, also from the step's own page), base's outside-client remove and group heads, base's post-and-swap and bottom sheet (decisions 731, 732), the owner's AI answers (AI-8: no "Heute" for a chore on the weekly card; AI-3: the automatic AI ask once per person and item, migration 016), one shared "move to a day" (AI-7), menu counts on the first page after a start, the "am" fix of a capture line, Eingang and Demnächst on base's group heads (Demnächst: one table, a "+" in each day's head). **Checked:** every branch's full tests on GitHub green before its merge; looked at in the browser (375 light, 1440 dark): Today and Alle tick in place (no reload, scroll kept, counts and toast swap), the quick-add sheet (opens, focus in the field, words marked, Enter adds, sheet closes), step delete → toast → Undo.
- **CI:** `.github/workflows/build.yml` is base's app template (dev.8): a push to a work branch starts nothing; `base/tools/check-gh.sh` starts the full run before a merge, and dev and main run on push.
- **Ready for release:** no stopgap is left. A release (0.7.4) needs the owner's yes through the coordinator; migrations 015 and 016 only add.
- **Search:** To-Do's declaration is planned in [SEARCH.md](SEARCH.md); it is built when base tags B1 and B2.
- Daily use (plan: [PLAN-daily-use.md](PLAN-daily-use.md), spec: mockup v3 in `docs/mockups/`) is built: tick in place, capture toast, Eingang, Demnächst, the new rows and wide table (a row opens the item's own page, no side panel), item page, shorter form with day buttons, menu counts, labels (settings, rows, item, form, filter in Alle), the quick-add sheet on a phone.
- Calendar door: `GET /api/v1/plannable`, `PUT .../progress` and new `POST /api/v1/items` (send as task, idempotent by app and ref). Shapes agreed with the Calendar chat; [DATES-WITH-CALENDAR.md](DATES-WITH-CALENDAR.md) (owner: each date has one owner).

## Open

- **Next step:** the release 0.7.4 waits for the owner's yes (everything since 0.7.3 is on dev, GitHub green). Eingang has no group head any more (the page title says it). Open owner call: the marking of the words a capture line names (`Pages/QuickAdd.js`) as a base part. Not looked at in a browser yet: a 4xx answer with parts, no script, the AI weekly card (the seed has none), the real Calendar against `POST /api/v1/items`, the quick-add sheet with a phone keyboard.
- **Plan after 1.0** (owner, 2026-12-19): [PLAN-best-in-class.md](PLAN-best-in-class.md), wave 0 (Google as guided setup on base's wizard) and four waves to match Todoist and Google Tasks; nothing built yet, four questions for his evening round.
- **Only on the old PC, not on GitHub:** walkthrough pictures (`~/.local/share/base-walkthrough/`), check logs (`~/.cache/base-check/`). Nothing else; no keys or accounts were set up for To-Do there.

- **Slice E** (planned slot from Calendar, chip "im Kalender: Do. 14:00"): waits until Calendar plans To-Do items into blocks.
- **Not checked:** the real Calendar against `POST /api/v1/items`; the quick-add sheet with a real phone keyboard. (Ticked labels after a form error: fixed on `base-2.0.1`.)
- The store catalog holds To-Do out of live until the docker-app guard exists; moving the hand-installed stack into the store is a later step.

## Stopgaps for base

None left in `src/Todo`: post-and-swap and the bottom sheet are the base's parts since base 2.0.1-dev.8 (13 Dec); the focus after a tick is base's since dev.10 (decision 738). Candidate for base, not a stopgap: the marking of the words a capture line names (`Pages/QuickAdd.js`).
