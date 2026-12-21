# Plan: as good as Todoist and Google Tasks, or better (2026-12-19)

The owner's order: To-Do should do everything the two do, as well or better: the simplicity of Google Tasks, the speed of Todoist, and what only JulOS can add. Few features that work very well beat many half-done ones. This page is planning only; nothing here is built yet. Each wave is shown to the owner before it is built (visible changes need his yes).

## Already there: keep, polish, do not plan again

| What | Where | Polish needed |
|---|---|---|
| Quick capture in one line: `#area`, `@label`, `+person`, `!1..3`, day words, weekdays, `d.m.`, "every/täglich/wöchentlich" | `Logic/Capture.cs`, bottom sheet `QuickAdd` | close the gaps to Todoist's grammar (wave 1.1) |
| Tick and undo in place, no reload, the focus stays | base post-and-swap | none |
| Inbox, Today, Upcoming, All with filters by kind, area, label | pages | saved views (wave 3.1) |
| AI: a sentence becomes an item; steps for a big task; area and size proposed once; weekly card for what lies around | `Logic/Ai`, `Workers/Ai` | priority in the proposal; several tasks at once (wave 2.1) |
| Push reminders through the hub | `Workers/Reminders`, `ReminderPage` | a time per item, tested on the phone (wave 4.1) |
| Google Tasks both ways | `GOOGLE-SYNC.md` | a guided setup (wave 0), a live test (wave 4.4) |
| Calendar doors: `plannable`, `progress`, "send as task" | `Service/PlanDoor.cs` | slice E (wave 2.2) |
| Fair rotation, away, repeat after the last done, history and numbers, private and household, bin with undo | core | none: these are what Todoist and Google lack |

## Wave 0: Google import as a guided setup (first, the owner sets Google up now)

base already has the shared wizard for every app (the guided setup, base decisions 796, 797, 802, 803) and the Google connection (decision 367). To-Do does not use the wizard yet: today the client upload and the connection are two bare settings pages. To-Do only declares steps; it builds no wizard of its own.

1. **(built)** **App step "Google einrichten"** (administrator, once). One screen per step at Google, each with its direct link and the exact values to copy (the redirect address comes from the site's address, with a copy button): project, Tasks API on, consent screen, web client. Then drop the client file. Done when the client is stored.
2. **(built, without the preview and the one-tap import)** **Person step "Google Tasks verbinden"** (each person, may skip). Connect, pick the Google lists, see a preview ("23 Aufgaben aus 'Einkauf' kommen in den Bereich 'Haushalt'"), then import with one tap. Done when the first sync has run.
3. **(was there already)** **Afterwards:** the settings page shows the sync state in words (last run, what failed, one button to fix it).
4. **For all apps (decided 2026-12-20: yes, with every app usable alone):** the Google client may be kept once, centrally in JulOS, but every app stays complete on its own (alone in Docker, in MatOS, without any hub):
   - **base:** the guide page of 0.1 becomes a base part for any outside provider (steps with direct links, the app's own return address to copy, the file drop, the guided-setup step), so Calendar and the others use it and do not copy it (C-14). The per-app setup stays the first-class path.
   - **base:** an app that is linked to a JulOS hub may take the client from the hub (a hub right, fetched over the hub link, kept sealed) as an optional shortcut; a client the app has itself always wins, and without a hub nothing changes.
   - **JulOS:** one Google page with the same guide; it keeps the one client, lists every linked app's return address to paste into the one web client at Google, and hands the client to the apps that hold the right.
   - **To-Do:** **(built: uses the base part instead of its own page, `OutsideSetup.ClientStep("google")`; the hub's client only when it has none of its own is not built)**

## Wave 1: speed (priority 1)

1. **Capture grammar like Todoist.** A time (`14 Uhr`, `14:30`, `abends`), a size (`30min`, `2h`), richer repeats (`alle 3 Tage`, `jeden 2. Montag`, `jeden Monat am 1.`, `werktags`), German and English. A fixed list of 40 test sentences is the measure; every sentence Todoist understands, we understand.
2. **Several tasks at once.** Pasting or typing several lines in the sheet makes one item per line. A preview shows them before saving.
3. **Quick add from every JulOS app.** A key and a button in the JulOS desk open To-Do's capture sheet over any app. Needs: a JulOS desk hook and a base part for a global sheet (built in base, C-14).
4. **Keyboard on a PC.** `q` new, `/` search, `j`/`k` move, `x` tick, `e` edit, `t` today, `1`–`3` priority, `?` the list of keys. A base part (keyboard layer), so every app gets it.
5. **Fewer clicks.** Set the date, priority and area right from the row (one tap, a small menu). Drag to order inside a list, and drag to a day in Upcoming (Google Tasks has "my order"). Target: tick 1 tap, new item 2 taps, move to another day 2 taps.
6. **No layout shifts.** Every page is measured on the phone and wide; a shift is a bug.

## Wave 2: AI and automation (priority 2)

1. **Speak several tasks (like Todoist Ramble).** Speak freely; the AI makes items with day, area, person and size, shown as proposals to confirm in one tap. Needs: speech to text through the JulOS AI gateway (ask the AI chat whether it exists), the browser's speech input as a fallback.
2. **Plan into the calendar** (slice E): Calendar puts the next steps and tasks into free slots; the row shows "im Kalender: Do. 14:00". Waits for Calendar's side.
3. **Collect from the other apps.** The door exists; connect notes (exams, homework), receipts (bills to pay), mail ("make this mail a task"), renovate. Each app's chat builds its sending side.
4. **Postponed again and again.** Count every move of an item; the item shows "5× verschoben", and the weekly card offers to split it, drop it or give it a fixed slot.
5. **Priority proposal** joins the area and size proposal.

## Wave 3: organisation (priority 3)

1. **Saved views.** A filter by priority, person, area, label and period, saved per person, shown in the menu ("Meine dringenden", "Diese Woche Haushalt"). One filter form, no query language.
2. **Templates.** Save a checklist or a project as a template; "new from template" (packing list, moving house). The template is an item with a flag, no second kind.
3. **Do date and deadline.** Keep "when I do it" (`due_on`) and add a separate "must be done by" (`deadline_on`). The deadline shows in red when near; Calendar plans before it. Touches the Calendar door (one more field) and Google (Google has one date: we send the do date).

## Wave 4: everyday use (priority 4)

1. **Reminders that come.** A time per item ("um 14:00", "30 min vorher"); push through the hub, and the base's Web Push when To-Do runs alone. Tested on the owner's phone.
2. **Quick access on the phone.** App shortcuts in the web app manifest ("Neue Aufgabe", "Heute"); the JulOS Today widget. A real home-screen widget is not possible for a web app; check again only with a native shell.
3. **Offline.** Today and the open items readable without a network; ticks and new items wait in a queue and are sent later. A base part (service worker and outbox, base has `pwa.js`), so every app gets it.
4. **Google sync stable.** A live test with the owner's account and the tests for every case in `GOOGLE-SYNC.md` section 2 (the sync state is wave 0.3).

## Order and dependencies

| Wave | Built in | Waits for |
|---|---|---|
| 0.1–0.3 | To-Do (declares steps on base's guided setup) | nothing |
| 0.4 | base + JulOS | base chief, JulOS chief (owner's yes 2026-12-20) |
| 1.1, 1.2, 1.5, 1.6 | To-Do | nothing |
| 1.3, 1.4 | base + JulOS | base chief, JulOS chief |
| 2.1 | To-Do + AI gateway | AI chat: speech to text |
| 2.2 | To-Do + Calendar | Calendar chat |
| 2.3 | the other apps | their chats |
| 2.4, 2.5, 3.x | To-Do | nothing (3.3 tells Calendar) |
| 4.1, 4.4 | To-Do | nothing |
| 4.2, 4.3 | base | base chief |

Start with wave 0, then wave 1 in To-Do (1.1, 1.2, 1.5) while base takes 1.3, 1.4 and 4.3 in parallel.

## Questions for the owner's evening round

1. Four things were decided "not in 1.0" on 2026-11-27: Kanban board, reminders by place, attachments, comments. Keep them out? Recommendation: keep out; a note in `notes` replaces attachments and comments.
2. Sections inside a project (Todoist has them)? Recommendation: no; steps and labels are enough.
3. Do date and deadline both (wave 3.3)? Recommendation: yes, like Todoist since 2024.
4. One Google client for all apps, set up once in JulOS (wave 0.4)? Decided 2026-12-20: yes, as an optional shortcut; each app keeps its own guided setup.
