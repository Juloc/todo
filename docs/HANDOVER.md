# todo: handover from the JulOS chief (2026-11-27)

## What the app is

Tasks that `notes` and other apps connect to. Note: `calendar` already has tasks (`src/Calendar/Tasks` in the calendar repository); agree the boundary with the calendar chat first.

## How this project works (the owner's process, same as calendar and finance)

1. You are the **chief chat** of this app: you plan, review and release it, and lead its build chats. One chief per project; JulOS, calendar, finance, notes (JuNotes), caddy, pages and drift each have their own.
2. Order: scope (`docs/SCOPE.md`, agreed with the owner), stock-taking of anything that exists (`docs/INVENTORY.md`), architecture (`docs/ARCHITECTURE.md`, reviewed by another chief), then milestones. Nothing is built before the scope is agreed.
3. The app is created from `base` (the base repository, `scripts/new-app.sh`); its rules (`docs/RULES.md`, `docs/CONTRACT.md`) apply. Plain SQL, no ORM; every API needs a session.
4. **The dev machine is small and overloaded** (5 cores, 12 GB for everything). At most two chats build at the same time across all projects; heavy jobs only through `devq` with `nice -n 10`, one at a time. Planning needs no build slot.
5. The owner answers best with short German messages and **questions as interactive forms**. He decides every release, deploy, push to a public repository and creation of a GitHub repository, each time with an explicit yes.
6. Nothing private in a repository: no names of real people, no hostnames, domains, IPs, keys or personal paths; commit with a GitHub noreply address.
7. AI for the app: through the JulOS AI gateway (`/api/ai/v1`, a key per app that the owner creates in JulOS and types into the app's settings himself). Questions about JulOS or the gateway go to the JulOS chief chat.

## First step

Read this file and `docs/BASE.md` in the JulOS repository (the family plan). Then write a short first draft of the scope questions for the owner and ask him the most important ones as a form. Do not create a GitHub repository or build anything yet.
