# State of the work (To-Do chief, 2026-12-12)

Short hand-over page. The older state is in [history/STATE-until-2026-12-11.md](history/STATE-until-2026-12-11.md).

## Where To-Do stands

- `dev` = **0.7.0-dev.2** (tag `v0.7.0-dev.2`, image `ghcr.io/juloc/todo:0.7.0-dev.2`). Live release on `main` is still 0.6.1; a release needs the owner's yes.
- Daily use (plan: [PLAN-daily-use.md](PLAN-daily-use.md), spec: mockup v3 in `docs/mockups/`) is built: tick in place, capture toast, Eingang, Demnächst, the new rows and wide table (a row opens the item's own page, no side panel), item page, shorter form with day buttons, menu counts, labels (settings, rows, item, form, filter in Alle), the quick-add sheet on a phone.
- Calendar door: `GET /api/v1/plannable`, `PUT .../progress` and new `POST /api/v1/items` (send as task, idempotent by app and ref). Shapes agreed with the Calendar chat; [DATES-WITH-CALENDAR.md](DATES-WITH-CALENDAR.md) (owner: each date has one owner).

## Open

- **Slice E** (planned slot from Calendar, chip "im Kalender: Do. 14:00"): waits until Calendar plans To-Do items into blocks.
- **Walkthrough faults older than this work:** `/settings/away` rows 41 px (UI-17), base's connect button without icon on `/settings/connections` (KIT-03), `/widgets/today` without script has no heading (PAGE-01).
- **Not checked:** the real Calendar against `POST /api/v1/items`; the quick-add sheet with a real phone keyboard; after a form error the label chooser shows the saved labels, not the ticked ones (base's `FormState` is internal).
- Menu counts live in memory: after an app start a person sees them only after opening Heute, Eingang or Demnächst.
- The store catalog holds To-Do out of live until the docker-app guard exists; moving the hand-installed stack into the store is a later step.

## Stopgaps for base (marked `stopgap for base`)

Post-and-swap (`TickInPlace.js`), add bar above the pill, two-digit pill badge, bottom sheet (quick add), the bin for shared rows (`ItemBin`: base's `Bin` checks `user_id`, items belong to the household). Base gaps were sent to the base chief on 2026-12-12.
