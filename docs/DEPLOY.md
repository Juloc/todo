# Deploying (nothing here is done by this repository)

The owner's stack repository takes `deploy/stack/docker-compose.yml`; the image comes from the release workflow. Nothing is pushed from a developer's machine, and every step below is the owner's, with his yes. Host names here are examples (`todo.example.com`, `hub.example.com`).

## The parts

- `.github/workflows/release.yml`: on a tag `vX.Y.Z` that equals `<Version>` in `Directory.Build.props`, it checks the stack file, builds and tests the code, then builds and pushes `ghcr.io/juloc/todo:X.Y.Z` (actions pinned by commit, fewest permissions: read the code, write packages). The digest goes to the run's summary. The first image comes with the first release after this file exists; `v0.2.1` and older have none.
- `deploy/stack/docker-compose.yml`: stack name `todo`, two services (`app`, `db` PostgreSQL 18, pinned to a minor version that Dependabot raises) and two volumes, `data` (the server's key file) and `db` (the database), as OPS-01 asks. **No variable, no `.env`, no secret, no init step** (OPS-02): the app needs no environment and finds the service `db` with the image's defaults; the database password is a fixed value in the file, because the database has no port and only the app of this stack reaches it. Health check, user and start command are in the image.
- **No published port** (the owner's decision, 2026-12-01: todo runs on the same Docker host as Caddy). The app joins the stack's own network and Caddy's external network `proxy`; Caddy reaches it as `todo-app-1:8080` (Compose project `todo`, service `app`). The database stays on the stack's own network only.
- `scripts/check-stack.sh` (run by CI on every push and by the release before the image is built): no variables, no env file, nothing beyond the minimal keys, at most two volumes, no published port on any service, the app on `proxy` and on the stack's own network, the database not on `proxy`, `proxy` declared external, no address or subnet in the file, and the image tag equal to `<Version>` or a dev tag (`dev-<sha>` of a dev image, `<Version>-dev.N` of a dev release); any other tag (`latest`, another version) is refused. So a release cannot forget to raise the tag in the stack file, and a dev stack can run a dev image.

## What the owner does

1. **Release.** The version in `Directory.Build.props`, the date in `CHANGELOG.md` and the tag in `deploy/stack/docker-compose.yml` are raised together in the release commit; then the tag `vX.Y.Z`. The workflow makes the image (Actions, run *release*; the digest in its summary). Before the first deploy, check that the server can pull `ghcr.io/juloc/todo` (the package's visibility on GitHub, or the server signed in to `ghcr.io`).
2. **Stack.** Copy `deploy/stack/docker-compose.yml` into the stack repository as the stack `todo`, create the stack in the Compose manager, sync from Git, deploy. In the stack repository, give the stack's default network a fixed subnet, as the other stacks there do, so Docker never picks one that overlaps the home network; that subnet stands only in the stack repository, never in this one (SEC-06).
3. **Proxy.** One route in Caddy for the app's public host name (for example `todo.example.com`) to `todo-app-1:8080`: a plain `reverse_proxy`, the `Host` header unchanged, `X-Forwarded-Proto: https`. Then, in the app, *Settings, Installation*: Caddy's network `proxy` as the trusted proxy (its subnet, from `docker network inspect proxy` on the server).
4. **First account.** `docker compose logs app` shows a setup code once. Opening `https://todo.example.com` and entering it makes the first account: the administrator (password, authenticator app, recovery codes).
5. **Sign-in through JulOS.** In JulOS, *sign-in centre*: register the app `todo` with the three addresses its connections page (`/settings/connections`) shows (return `https://todo.example.com/api/auth/hub/callback`, after sign-out `https://todo.example.com/`, back-channel logout `https://todo.example.com/api/auth/hub/backchannel-logout`) and the roles `admin, member`. JulOS shows the client id and a secret once: enter both, with JulOS's address (`https://hub.example.com`), on that page, check, switch on. The family gets the role **`member`** per person in JulOS; the owner has `admin` anyway. A person without a role sees "No access". The own form keeps working when JulOS is away (AUTH-13).
6. **Backups.** Both volumes, `data` and `db`. Without the key file in `data`, nobody can sign in with the stored authenticator secrets.
7. **Update.** Raise the tag in the stack file, sync, deploy. The database is brought up to date at the start (DATA-02).

## The switch day (todo 1.0 and calendar 1.0)

Calendar's tasks move into todo once. The order is agreed with the calendar chat; the rehearsal does the same on copies of both databases first, and the real export is the owner's data and runs only on his go.

1. **Back up both databases** (todo's `db` and calendar's).
2. **Stop calendar 0.2.0**, volumes kept.
3. **Run calendar's export** (`scripts/export-tasks.sql`): one JSON file, version 1.
4. **Deploy todo 1.0 and import.** An administrator opens *Settings, Calendar, Import*, uploads the file, checks the counts, chooses the todo person for each calendar person, and confirms (the page asks for a fresh confirmation). A second import of the same file changes nothing, so a half-done day can be repeated.
5. **Deploy calendar 1.0 and connect it to todo** with the scope `plan` (*Settings, Connect to another app*, on calendar's side; todo's consent text names what it may do).
6. **Each person turns on "Plan my items in the calendar"** (*Settings, Calendar*), connects Google again and sets their routines again.

## What the caddy chat does

Nothing in its code: the route of step 3 is a normal proxy route the owner adds in the app. Todo needs no WebSockets, no path rewrite and no gate in front (it has its own sign-in).

## Not checked

The stack has not run on the owner's server. It is checked by `docker compose config` and `scripts/check-stack.sh`; the same image and the same two services run in every test stack of this repository.
