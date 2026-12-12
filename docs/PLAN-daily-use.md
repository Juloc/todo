# Plan: To-Do for daily use (chief, 2026-12-11)

The owner chose on 2026-12-11: all eight findings of the walkthrough, mockup v3 (`docs/mockups/2026-12-11-daily-use-v3.html` and `.png`, the spec in its values), labels now, dates with Calendar "each date has one owner" ([DATES-WITH-CALENDAR.md](DATES-WITH-CALENDAR.md)). Model for structure: the well-known calm to-do apps (inbox, today, upcoming, projects, quick add, priorities, labels); the look is the app's own (base tokens, base pill at the bottom on a phone). Opus plans and checks, Sonnet builds each slice from this page; the chief checks every slice (diff, then 375 and 1440 px, light and dark) before it is merged into `daily-use`, and `daily-use` into `dev`.

## Small decisions in this plan

- Priority keeps the three levels of the calendar door (1 high, 2 normal, 3 low): 1 is a red ring, 2 a plain ring, 3 an accent ring. The mockup's amber ring is not used, so the door's contract stays as agreed.
- A late item shows its date in red; the ring colour is only the priority.
- In the capture line `@word` is a label and `+word` a person (as in the common to-do apps); `#word` stays the area, `!1`/`!2`/`!3` set the priority. The old `@person` is read as a person once more only when no label of that name exists, so old habits keep working for a while.
- "Haushalt" is not written in a row (it is the normal case); a row says "Privat" or "für sam" when it differs.
- Eingang (inbox) = open items without a day and without an area.
- base has no per-person entries in the sidebar (areas, labels) and no phone header with the page title in the bar: To-Do builds stopgaps where it can (marked `stopgap for base`) and the chief tells base once at the end.

## Slices (one Sonnet builder each; never two on the same files)

**A. Behaviour (running, branch `tick-in-place`):** tick and undo in place on Today and Alle without a reload (stopgap script, base has no post-and-swap); capture toast says what, when and where with a link; `scripts/check-stack.sh` accepts dev tags.

**B. Lists and item (branch `look-lists`, after A is merged):** files `TodayPage.cs`, `TodayTable.cs`, `ItemsPage.cs`, `ItemPage.cs`, `ItemFormPages.cs`, `app.css`, texts.
1. Rows as in v3: no card around the list on a phone, a hairline between rows, ring by priority, title in full (wraps on a phone, one line with ellipsis only on a wide screen), meta line with small icons (repeat, time in accent, area, person/Privat, label), red date when late; no "Hausarbeit"/"Aufgabe" word and no status pill in a row.
2. Wide (from 1000 px): dense rows of 38 px, columns Title | Fällig | Bereich | Für; no columns Art and Stand; the item opens in base's `SidePanel` on the right through `TablePanel` (`?panel=<id>` without script).
3. Item on a phone and in the panel: ring and title, note, facts with icons (Fällig, Wiederholung, Bereich, Für, Dauer, Labels), "Verlauf" folded to one line (its own page or a fold), actions "Erledigt" (primary) and "Verschieben" at the bottom above the pill, edit and "…" (Früher erledigt, Löschen) in the top bar.
4. Phone header: the page title in the top bar as in v3 (stopgap in `app.css` if base has no switch; `PageBody.WithoutHead` and `AppFrame` were checked: no per-page phone option).
5. New/edit form shorter: kind, title, day buttons Heute / Morgen / Wochenende / Nächste Woche / Datum, time, area, for whom; "Mehr" (details/summary, no script) holds note, duration, planning, reminder, priority.
Done when: the five v3 screens Heute, Alle, Eintrag (phone) and the window (wide) match the mockup at 375 and 1440, light and dark; no page wider than the screen; check green.

**C. Eingang and Demnächst (branch `upcoming`, in parallel with B, other files):** new pages `InboxPage.cs`, `UpcomingPage.cs`, places in `TodoHost.cs`, texts, `scripts/walkthrough-pages.txt`, `budget-seed.sql`.
1. `/upcoming` "Demnächst": base's week strip, then the next 14 days as day groups ("11. Dez. · Heute · Freitag"), each with its items (chores' next occurrence too) and a link "Aufgabe hinzufügen" that opens the new form with that day; a day without items shows only its link for the first 7 days.
2. `/inbox` "Eingang": open items without day and without area, newest first.
3. Places: Eingang, Heute, Demnächst, Alle (+ Einstellungen at the foot) with count badges (`page.Badge` / an `IMenuBadges` that answers from memory). On a phone the pill shows Heute, Demnächst, Alle, Einstellungen; Eingang is the first chip of Alle on a phone if base cannot leave a place out of the pill.
4. Today: "Demnächst · n" folded under the day's groups, linking to `/upcoming`.
Done when: both pages match v3 at 375/1440 light/dark; page budgets hold; check green.

**D. Labels and quick add (branch `labels`, after B and C):** migration `011_labels.sql` (label: id, owner_id null = household, name, colour index; item_label), `Logic/Capture.cs` (`@label`, `+person`, `!1..3`, the fallback above), Settings page `/settings/labels` like areas, labels in the facts, rows and the item form, filter chips in Alle, the door `plannable` unchanged.
1. Quick add on a phone: the bottom bar "Aufgabe hinzufügen" opens a sheet as in v3 (input, recognised words highlighted, chips for date, priority, reminder, repeat, the area chooser, send); the highlighting is a small script; without script the sheet is a plain form that posts to `/capture`. On a wide screen the add row at the top of the list.
2. Tests (pure logic): capture parsing of `@label`, `+person`, `!1`, the old `@person` fallback, a label and an area of the same word; permissions of label rows (a private label of another person never shows).
Done when: the quick-add sheet matches v3; labels can be made, set, filtered and shown; check green.

**E. Dates with Calendar (later, needs the Calendar chat):** `progress planned` with `start`/`end` stored per item and person; chip "im Kalender: Do. 14:00" on rows and the item. Built only after Calendar's side is agreed.

**F. "Send as task" from Calendar (after D, asked by the Calendar chief on 2026-12-12):** `POST /api/v1/items` in `PlanDoor`, scope `plan`, body `{sub, ref, title, dueOn?, dueTime?, minutes?, note?}`; idempotent by (app, ref) (a unique row per app and ref); the item is private to that person, without area, so it lands in Eingang; 201 `{id, version}`, 200 on a repeat, 404 when the person's switch is off or unknown, 400 on a bad field. Tests: idempotence, the switch, another person's `sub` never writes into someone else's list. Shape sent to the Calendar chat; built as told unless it asks for more fields.

## After each slice

The chief reads the diff, runs the app with the walkthrough seed, looks at 375 and 1440 in light and dark, then merges into `daily-use`. After D: `base/tools/check.sh` green, merge into `dev`, dev tag `v0.7.0-dev.N` (the image workflow builds it), deploy the stack on the server, look at it in the JulOS desk window, report.
