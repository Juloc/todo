# To-Do: rules of this repository

What the household has to do: chores that come back, tasks, checklists and projects, household or private, with history, Google Tasks sync, To-Do blocks for Calendar and AI help. Built on the shared framework.

`base/` is a copy and is never edited here; a fault or a missing part is mended in the base repository. How an app is built: [base/START.md](base/START.md). What runs and what is open: [docs/STATE.md](docs/STATE.md).

## Special here

- Who sees an item is written once, in `src/Todo/Logic/Visible.cs`; every read and write uses it, also for lines, history, labels and reminders. A private item is seen only by its person and the people they share it with, not by an administrator and not by the AI of another person.
- A completion is never deleted silently; all numbers come from the history. Deleting puts an item in the bin.
- Every change checks the version of the item. An undo of the AI is refused when a person changed something since.
- Google Tasks: only the person's own private items of a linked area travel. Read [docs/GOOGLE-SYNC.md](docs/GOOGLE-SYNC.md) section 2 before touching the sync.
- The doors for Calendar (`Service/PlanDoor.cs`) work only for people who switched them on; one date has one owner ([docs/DATES-WITH-CALENDAR.md](docs/DATES-WITH-CALENDAR.md)).
- The colour is one variable in `Assets/app.css`, the same as in `TodoHost.cs`; the app has no styles of its own.
- Nothing private in the repository, also not in tests and pictures.

## Where things are

`src/Todo/`: `TodoHost.cs` (what the app is), `Data/` (records), `Logic/` (pure rules such as `Capture`, `Recurrence`, `Visible`), `Service/` (one class per operation, the only door to the data), `Pages/`, `Components/`, `Workers/`, `Integrations/`, `Texts/` (de, en), `Migrations/` (numbered, only added).

[ARCHITECTURE](docs/ARCHITECTURE.md) (read by section), [SCOPE](docs/SCOPE.md), [DECISIONS](docs/DECISIONS.md), [DEVELOPMENT](docs/DEVELOPMENT.md), [DEPLOY](docs/DEPLOY.md), [LESSONS](docs/LESSONS.md), plans in [STATE](docs/STATE.md).

## Run and check

- Run: `docker compose -f docker-compose.yml -f docker-compose.build.yml up -d --build`; without Docker see [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).
- Test what you changed: `devq nice -n 10 dotnet test --project tests/Todo.Tests/Todo.Tests.csproj -- --filter-class "*<Name>*"` with `BASE_TEST_DB` set. All checks run on GitHub on every push to `dev`.
- Keep `scripts/walkthrough-seed.sql` and `scripts/walkthrough-pages.txt` in step, so every list is walked with rows in it.
- Quick to the dev server, tests run beside it on GitHub; only what touches data, database, sign-in or rights, and a release, waits for green.
