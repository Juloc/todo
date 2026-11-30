# Todo: working rules

Built on the shared base of the app family. base version: **0.4.12** (the copy in `base/`).

1. **The rulebook is [base/RULES.md](base/RULES.md).** Every rule there applies here; cite the numbers (`AUTH-03`) in comments and reviews. A SHOULD rule that this app does not follow is written down with its reason in `docs/DECISIONS.md`.
2. **`base/` is a copy and is never edited here** (CODE-07). A change to it goes into the base repository and comes back with its `scripts/sync-base.sh`; `scripts/check-app.sh` shows drift. After a sync, the version above changes with it.
3. **A part of the interface comes from the base** (CODE-07). **Before building a page, look at the catalogue** (`/base/catalog.html`, KIT-02) and use what is there: `shell()`, `field()`, `openDialog()`, `toast()`, `emptyState()`, icons through `icon()`. A part the catalogue lacks: tell the base chief chat at once, build it here as a stopgap with a comment naming the base so your work goes on, then hand it over; when the base has it, switch to the base's part and remove your own.
4. **The colour of this app is one variable** (COLOR-01): `--accent-hue: 299` in `src/Todo/wwwroot/app.css` (or `--accent-color` with any CSS colour, since 0.4.0). No colour values anywhere else.
5. **Every text goes through `t()`** in German and English (I18N-01); the server answers failures with a code that has a text (I18N-02).
6. **The server:** endpoints under `/api` are behind the guard (SEC-03, SEC-04); take the person from `ctx.Person()`, check input with a `Validator` (FORM-02), name the owner in every SQL statement, or the person a row is shared with through an explicit share (DATA-03), return `Result` or `Error` (CODE-04). Schema changes are a new numbered script in `Migrations/` (DATA-02). A new setting gets a `SettingRule` (OPS-03). An endpoint that needs a role is mapped with `.RequireRole("admin")` (SEC-03). What the app is (name, description, icon, roles, `AccentHue` equal to `--accent-hue`) stands once in the `BaseAppOptions` of `Program.cs`; `/api/about`, the web manifest, the icons and the service worker are made from it (CONTRACT-02, SEC-08). An app that names a colour (`--accent-color`) writes the same as `AccentColor`; more static files for offline go into `ShellPaths`. Pages of its own around a sign-in use `authCard()` and `stateCard()` of `/base/gate.js`; `app.js` calls `pwa()` once.
7. **No new packages, no build step in the browser, no variables in the Compose file** (CODE-02, CODE-06, OPS-02).
8. **Nothing private in the repository** (SEC-06). **Never type a real password**; test accounts are throwaway values on localhost.
9. **Verify by running** (TEST-02): `docker compose up -d --build`, then look at the change at 375 px and wide, light and dark. Say what was not checked.
10. **Docs change with behaviour.** Commits are small with a clear subject.
11. **The README is the product page** (DOC-01 to DOC-04): in English, written for the person who uses the app (what they get, not how it is built), screenshots with made-up data, how to install it, links to `docs/`. Work notes, plans, decisions, structure and anything the owner said go to `docs/`, never into the README. When the example feature is replaced, the README is rewritten for what the app is for.
12. **Read `base/LESSONS.md` and `docs/LESSONS.md` before work** (DOC-06). After a mishap write three lines in `docs/LESSONS.md` (what happened, why, what prevents it now); tell the base chief chat when other apps can learn from it.
12. **A release renews the README and is a GitHub Release** (DOC-05): read the README against the version, make the screenshots again when something visible changed, tag, then `gh release create vX.Y.Z --notes-file <notes>` with notes for the people who use the app, from `CHANGELOG.md`.

## Map

| Where | What |
|---|---|
| `src/Todo/Program.cs` | Start: `AddBase`, `StartBaseAsync`, `UseBase`, `MapBase`, then the app's own services and endpoints. |
| `src/Todo/Chores/`, `src/Todo/Areas/` | Chores, their rule (`Recurrence`), their numbers (`ChoreStats`), the person's day (`PersonDay`), stores and endpoints. |
| `tests/Todo.Tests/`, `scripts/test.sh` | The recurring rule and the statistics (pure), the owner checks against PostgreSQL (`OwnerTests`). |
| `dev/screenshots.sh` | The README pictures with made-up data. |
| `deploy/stack/`, `.github/workflows/release.yml`, `scripts/check-stack.sh` | The production stack (port 8108), the image of a release, the check of the stack file ([docs/DEPLOY.md](docs/DEPLOY.md)). |
| `src/Todo/Migrations/` | The app's numbered SQL scripts (`NNN_name.sql`). |
| `src/Todo/wwwroot/` | `index.html`, `app.css` (the accent), `app.js` (frame, settings), `chores.js` (pages), `i18n/` (texts). |
| `base/` | The copy of the base: C# modules (`src/Base.*`), the look (`ui/`), `RULES.md`, `VERSION`, `MANIFEST`. |
| `Dockerfile`, `docker-compose.yml` | One container plus PostgreSQL, volumes `data` and `db` (OPS-01); the Compose file is minimal, the rest is in the image (OPS-02). |
