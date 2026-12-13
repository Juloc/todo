# State of the work (To-Do chief, 2026-12-13)

Short hand-over page. The older state is in [history/STATE-until-2026-12-11.md](history/STATE-until-2026-12-11.md).

## Where To-Do stands

- `main` = `dev` = **0.7.3** (tag `v0.7.3`, GitHub Release, built on base 2.0.0-dev.74, first fully green check). 0.7.0 to 0.7.3 were released in the night of 12 to 13 December under the owner's night order. Not live: the owner installs from the store ("Vergessen" on the old todo stack first). Development moved to Debian in WSL on 13 December.
- `dev` is on **base 2.0.0** with three leftovers of the user test fixed (done row keeps its Bereich, 44 px hit areas for filter chips and step rings): release-ready as **0.7.4** (full check green with walkthrough, 13 Dec). The release needs the owner's yes; the base asks of 13 December (a page names its place; undo toast names the thing) wait for base 2.0.1.
- Daily use (plan: [PLAN-daily-use.md](PLAN-daily-use.md), spec: mockup v3 in `docs/mockups/`) is built: tick in place, capture toast, Eingang, Demnächst, the new rows and wide table (a row opens the item's own page, no side panel), item page, shorter form with day buttons, menu counts, labels (settings, rows, item, form, filter in Alle), the quick-add sheet on a phone.
- Calendar door: `GET /api/v1/plannable`, `PUT .../progress` and new `POST /api/v1/items` (send as task, idempotent by app and ref). Shapes agreed with the Calendar chat; [DATES-WITH-CALENDAR.md](DATES-WITH-CALENDAR.md) (owner: each date has one owner).

## Open

- **For base 2.0.1 (sent):** an item opened from Heute marks "Alle" in the phone pill; the delete toast does not name the item.
- **Slice E** (planned slot from Calendar, chip "im Kalender: Do. 14:00"): waits until Calendar plans To-Do items into blocks.
- **Not checked:** the real Calendar against `POST /api/v1/items`; the quick-add sheet with a real phone keyboard; after a form error the label chooser shows the saved labels, not the ticked ones (base's `FormState` is internal).
- Menu counts live in memory: after an app start a person sees them only after opening Heute, Eingang or Demnächst.
- The store catalog holds To-Do out of live until the docker-app guard exists; moving the hand-installed stack into the store is a later step.

## Stopgaps for base (marked `stopgap for base`)

Post-and-swap (`TickInPlace.js`), add bar above the pill, two-digit pill badge, bottom sheet (quick add), the bin for shared rows (`ItemBin`: base's `Bin` checks `user_id`, items belong to the household). Base gaps were sent to the base chief on 2026-12-12.
