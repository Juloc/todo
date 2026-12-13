# State of the work (To-Do chief, 2026-12-13)

Short hand-over page. The older state is in [history/STATE-until-2026-12-11.md](history/STATE-until-2026-12-11.md).

## Where To-Do stands

- `main` = **0.7.3** (tag `v0.7.3`, GitHub Release, built on base 2.0.0-dev.74, first fully green check). 0.7.0 to 0.7.3 were released in the night of 12 to 13 December under the owner's night order. Not live: the owner installs from the store ("Vergessen" on the old todo stack first). Development moved to Debian in WSL on 13 December.
- `dev` is on **base 2.0.0** with three leftovers of the user test fixed; branch `base-2.0.1` (local, base 2.0.1-dev.2) drops the pill badge stopgap and keeps ticked labels after a form error. **No release while any stopgap is in the app (owner, 13 Dec):** 0.7.4 waits for base's parts for the five stopgaps below and for the two phone fixes in base 2.0.1-dev.3 (a page names its place; the delete toast names the thing via `IHintNames`). Then: switch, remove the stopgaps, full check, own look, the owner's yes.
- Daily use (plan: [PLAN-daily-use.md](PLAN-daily-use.md), spec: mockup v3 in `docs/mockups/`) is built: tick in place, capture toast, Eingang, Demnächst, the new rows and wide table (a row opens the item's own page, no side panel), item page, shorter form with day buttons, menu counts, labels (settings, rows, item, form, filter in Alle), the quick-add sheet on a phone.
- Calendar door: `GET /api/v1/plannable`, `PUT .../progress` and new `POST /api/v1/items` (send as task, idempotent by app and ref). Shapes agreed with the Calendar chat; [DATES-WITH-CALENDAR.md](DATES-WITH-CALENDAR.md) (owner: each date has one owner).

## Open

- **For base 2.0.1 (sent):** an item opened from Heute marks "Alle" in the phone pill; the delete toast does not name the item.
- **Slice E** (planned slot from Calendar, chip "im Kalender: Do. 14:00"): waits until Calendar plans To-Do items into blocks.
- **Not checked:** the real Calendar against `POST /api/v1/items`; the quick-add sheet with a real phone keyboard; after a form error the label chooser shows the saved labels, not the ticked ones (base's `FormState` is internal).
- Menu counts live in memory: after an app start a person sees them only after opening Heute, Eingang or Demnächst.
- The store catalog holds To-Do out of live until the docker-app guard exists; moving the hand-installed stack into the store is a later step.

## Stopgaps for base (marked `stopgap for base`)

Five, all sent to the base chief on 13 Dec; each goes when base tags its part: post-and-swap (`TickInPlace.cs/.js`), bottom sheet with quick add (`AddBar.cs`, `QuickAdd.js`, app.css `.qa`), the bin for shared rows (`ItemBin`: base's `Bin` checks `user_id`, items belong to the household), table group with a rich title (`TodayTable.cs`), remove an outside client (`GoogleServices.cs`). The two-digit pill badge goes with base 2.0.1-dev.2 (branch `base-2.0.1`).
