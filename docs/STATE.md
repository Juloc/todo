# State of the work (To-Do chief, 2026-12-13)

Short hand-over page. The older state is in [history/STATE-until-2026-12-11.md](history/STATE-until-2026-12-11.md).

## Where To-Do stands

- `main` = **0.7.3** (tag `v0.7.3`, GitHub Release, built on base 2.0.0-dev.74, first fully green check). 0.7.0 to 0.7.3 were released in the night of 12 to 13 December under the owner's night order. Not live: the owner installs from the store ("Vergessen" on the old todo stack first). Development moved to Debian in WSL on 13 December.
- `dev` (cf385ee) is on **base 2.0.1-dev.3** with the bundle of 13 Dec: the two phone fixes (a page names its place; the delete toast names the item), the pill-badge stopgap gone, ticked labels kept after a form error, the confirmed faults of the review ([reviews/2026-12-13-FIXES.md](reviews/2026-12-13-FIXES.md), two of them security) and eight of the owner's nine choices (DECISIONS, 13 Dec). **Checked:** full `base/tools/check.sh` green on cf385ee (13 Dec 17:44; the one walkthrough fault is on base's own `base-catalog` page); pages looked at (Today phone, item page phone dark and wide dark). Branch `base-2.0.1` holds the same commit and can be deleted.
- **CI:** `.github/workflows/build.yml` follows base's app template; `bash <(git -C ../base show origin/dev:tools/check-gh.sh)` runs the quick check on GitHub (proven 13 Dec: red for real faults, then green). Gap reported to base: on GitHub the names of failing tests are hidden (ANSI codes before `failed`); name them with a local `check.sh --quick`.
- **Ready for release:** not yet. No release while any stopgap is in the app (owner, 13 Dec); base dev.4 brings the bin on an owner key, remove-client and the rich group title; post-and-swap and the bottom sheet are with the second base chief.
- **Waits for base dev.4:** choice (1), a deleted project step goes to the bin with Undo (built on base's bin, not on the stopgap).
- **Search:** To-Do's declaration is planned in [SEARCH.md](SEARCH.md); it is built when base tags B1 and B2.
- Daily use (plan: [PLAN-daily-use.md](PLAN-daily-use.md), spec: mockup v3 in `docs/mockups/`) is built: tick in place, capture toast, Eingang, Demnächst, the new rows and wide table (a row opens the item's own page, no side panel), item page, shorter form with day buttons, menu counts, labels (settings, rows, item, form, filter in Alle), the quick-add sheet on a phone.
- Calendar door: `GET /api/v1/plannable`, `PUT .../progress` and new `POST /api/v1/items` (send as task, idempotent by app and ref). Shapes agreed with the Calendar chat; [DATES-WITH-CALENDAR.md](DATES-WITH-CALENDAR.md) (owner: each date has one owner).

## Open

- **Next step:** when base tags 2.0.1-dev.4: sync (`scripts/sync-base.sh ../todo --pre` from base), switch the bin, remove-client and group-title stopgaps to base's parts, build choice (1).
- **Owner question, not yet asked:** AI-8, what "Today" on the AI weekly card does for a chore (now it does nothing but marks the line done).
- Small leftover: in "Abholen 10 am Montag" the word "am" stays in the title (no time is guessed; "Montag" is the day).
- **Only on the old PC, not on GitHub:** walkthrough pictures (`~/.local/share/base-walkthrough/`), check logs (`~/.cache/base-check/`). Nothing else; no keys or accounts were set up for To-Do there.

- **Slice E** (planned slot from Calendar, chip "im Kalender: Do. 14:00"): waits until Calendar plans To-Do items into blocks.
- **Not checked:** the real Calendar against `POST /api/v1/items`; the quick-add sheet with a real phone keyboard. (Ticked labels after a form error: fixed on `base-2.0.1`.)
- Menu counts live in memory: after an app start a person sees them only after opening Heute, Eingang or Demnächst.
- The store catalog holds To-Do out of live until the docker-app guard exists; moving the hand-installed stack into the store is a later step.

## Stopgaps for base (marked `stopgap for base`)

Five, all sent to the base chief on 13 Dec; each goes when base tags its part: post-and-swap (`TickInPlace.cs/.js`), bottom sheet with quick add (`AddBar.cs`, `QuickAdd.js`, app.css `.qa`), the bin for shared rows (`ItemBin`: base's `Bin` checks `user_id`, items belong to the household), table group with a rich title (`TodayTable.cs`), remove an outside client (`GoogleServices.cs`). The two-digit pill badge goes with base 2.0.1-dev.2 (branch `base-2.0.1`).
