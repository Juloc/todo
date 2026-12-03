# Google Tasks sync (both ways)

Design of 2026-12-03. The owner decided "sync both ways" on 2026-12-03; this page replaces the old scope rule 3 ("Google is only read, `tasks.readonly`") and the "writing to Google Tasks" line of the out-of-scope list. A person connects their own Google account; their Google task lists and their private Todo items then stay in step: create, change, tick and delete on either side.

Status: backend, stand-in and tests first (this branch). **No pages yet:** the owner sees a mockup first (`ui-designer`, live page `todo/google`). The services below are what the pages will call.

## 0. What I read at Google (2026-12-03, C-17)

Sources: `developers.google.com/workspace/tasks/reference/rest/v1/{tasks, tasks/list, tasks/insert, tasks/patch, tasks/delete, tasks/move, tasklists, tasklists/list}`, `.../tasks/auth`, `.../tasks/limits`.

- **Scope:** `https://www.googleapis.com/auth/tasks` (full: create, edit, organize, delete). Writes (insert, patch, delete, move) accept only this scope; reads accept it or `tasks.readonly`. The page does not name the sensitivity class (unconfirmed; the owner sees it under Data Access in the console). A public app with such a scope goes through Google's verification; while unverified, Google shows the "unverified app" screen.
- **Lists:** `GET /tasks/v1/users/@me/lists` (`maxResults` default and max 1000, `pageToken`). `TaskList`: `id`, `title` (up to 1024), `updated`, `etag`.
- **Tasks:** `GET /tasks/v1/lists/{list}/tasks`: `maxResults` default 20, **max 100**; `showCompleted` (default true; tasks completed in Google's own clients also need `showHidden`), `showHidden`, `showDeleted` (default false), `updatedMin` (RFC 3339 lower bound on the last change), `dueMin/dueMax`, `completedMin/Max`, `pageToken`; answer `items[]`, `nextPageToken`.
- **Task fields:** `id`, `etag`, `title` (up to 1024), `notes` (up to 8192), `status` (`needsAction` or `completed`), `due` (**date only, the time of day is discarded; it marks the day it is scheduled, not a deadline**), `completed` (time), `updated`, `deleted`, `hidden` (set when a completed task was hidden by clearing the list), `parent` and `position` (**output only**, changed by `move`), `links`, `webViewLink`.
- **Writes:** `POST .../tasks` (insert; query `parent`, `previous` place it), `PATCH .../tasks/{task}` (partial update), `DELETE .../tasks/{task}` (empty answer), `POST .../tasks/{task}/move` (`parent`, `previous`, `destinationTasklist`).
- **Limits stated:** 20 000 non-hidden tasks per list, 100 000 in total; 2000 subtasks per task; "assigned and repeating tasks can't be parents or be moved under a parent". Courtesy limit 50 000 queries a day for the API; the per-minute figures on the limits page (300 queries and 30 writes per user and minute) are written for the Tasks MCP server, not for the REST API, so I take them as a careful ceiling, not as the rule.
- **Not stated anywhere I read (unconfirmed):** a maximum depth of subtasks (the app treats Google's own UI as one level and flattens deeper ones); how repeating tasks of Google's apps look through the REST API (the app reads them as ordinary tasks and never writes a repeat); whether `deleted` can be patched back to false; the exact rate-limit error reasons (the client takes 429 and 403 with the reasons `rateLimitExceeded`, `userRateLimitExceeded`, `quotaExceeded`, as Calendar does, and everything else 403 as a refusal).
- **No push at Google for Tasks** (I found no watch or webhook in the reference): the app polls with `updatedMin`.

## 1. What is synced: the mapping

A **link** joins one Google list to one **private area of the person** (`google_list`). Only items of that person that sit in a linked area are synced.

| Google | Todo | Notes |
|---|---|---|
| task list (chosen by the person) | a private area of the person | a new list makes a new private area with the list's title; an existing own area can be chosen instead. Several lists, one area each |
| task | an item in that area, **private** (`owner_id` = the person) | one link row per item (`google_link`) |
| `title` (1024) | `title` (200) | cut at 200 characters, control characters removed |
| `notes` (8192) | `note` (2000) | cut at 2000 |
| `due` (a date) | `due_on` of a one-off item | only the date; the first ten characters of Google's text, never moved by a time zone |
| `status: completed` | a one-off item `done` (one completion, source `google`) | ticking either side ticks the other |
| a deeper task (`parent`) | an item with `parent_id` (one level) | Google to Todo and insert from Todo; see subtasks below |

**Never leaves Todo:** household items (`owner_id` is null), private items of other people, items outside a linked area, the **completion history** and every number made from it (last done, usual gap, the year squares), who did what, the rule fields of a chore (the rhythm itself), `minutes`, the area names of areas that are not linked, shares, the AI's proposals. A **note** goes to Google (it is the task's own text and the person linked the list on purpose). An item that is made the household's, moved out of a linked area or taken out of the link leaves Google: its task is **deleted at Google** and the link ends (the item stays in Todo).

**Repeating chores.** Google's REST API has no way to write a repeat. A chore (an item with a rule) therefore appears as **one open task whose `due` is the next due day** Todo derives. The rhythm stays in Todo only.
- Ticked in Todo: the next due day moves, the task is patched with the new `due` and stays `needsAction` (no completed copy is left behind). A chore without a next day yet ("after" the last time, before its first completion) has the due day of its first day.
- Ticked in Google: the task arrives `completed` with its time; Todo writes a **completion** (source `google`, done on that day in the person's zone), derives the next day and, in the same sync, **re-opens the task** with the new `due` (a patch `needsAction`, `completed` cleared). The person sees the task come back with the next date.
- A changed `due` in Google is **not** taken for a chore (Todo owns the schedule); the sync puts the derived day back and writes a log line. Title and note changes are taken.
- A paused chore is synced like any other (its due day stays).

**Subtasks.** The pull takes a task with a `parent` as an item whose `parent_id` is the parent's item (one level; a task below a subtask is attached to its top parent) and marks the parent `holds = 'checklist'`. A push of a new child inserts it with the query `parent`. Moving a task to another parent is **not** pushed in this slice (Todo has no page that moves a step before milestone 3; `move` is only used then). Google's note that repeating tasks cannot be parents is a refusal the writer reports as `refused` for that item.

## 2. Conflicts, deletes, loops

**What the sync compares.** The *fields* of a pair are title, note, due day and done. Per link the app keeps `synced_hash`, the hash of the fields **as both sides last agreed** (`Fingerprint`). That is the only measure of "who changed":
- Google changed when the hash of Google's fields differs from `synced_hash`.
- Todo changed when the hash of Todo's fields differs from `synced_hash`. (Todo's triggers also queue an outbox row, but the outbox only says "look at this item", the hash decides.)

**No echo (loops).** (1) Every write the sync makes into Todo runs in a transaction that sets `todo.sync = on`; the trigger that queues pushes **skips** it, so a pulled change never goes back out. (2) After a push Google bumps `updated`; on the next pull the task's fields still hash to `synced_hash` (the app stored the hash of what it sent, after Google's answer), so it counts as "nothing changed". (3) A pull sets `synced_hash` to the fields it applied. Tests: a pull with unchanged fields writes nothing and queues nothing; a push does not return as a change.

**Conflicts: last change wins by updated time.** When both sides changed since `synced_hash`: Google's `updated` is compared with the item's `updated_at`; the **newer wins** completely (all four fields), the loser is overwritten, and a **log line** says so (`google_log`: kind `conflict`, which side won, the item id, never the text). Equal times: Todo wins. Done is never lost silently: if the loser had it ticked, the log line says "tick overwritten" (a completion in Todo is history and stays in any case, scope rule 2; Todo's completion rows are never deleted by the sync).

**Deletes.**
- Todo to Google: deleting an item (`DeleteItem`) queues a delete outbox row (kept without the item: list id and task id); the writer sends `DELETE` and treats 404 and 410 as done.
- Google to Todo, **deleted** (`deleted: true`, seen because the pull uses `showDeleted=true`): the item is **not** deleted. It is **removed with its Undo**: `state = 'dropped'` and `removed_by_sync_at`, so it disappears from Today and All, its history stays, the link ends, a log line is written. The service `RestoreSyncRemoval` (the Undo; a page will offer it for **30 days**) opens it again and queues an insert. After 30 days the worker deletes a removed item that has **no completions**; one with completions stays dropped (the history is the owner's, scope rule 2).
- Google to Todo, **hidden** (a completed task that Google's "clear completed" hid): not a removal. The item stays as it is (done), the link is closed (`closed_at`), no more writes. Reason: clearing completed tasks is housekeeping, not "I do not want this any more".
- Deleting a whole Google list, or a list vanishing from the account: the link row is kept with `gone`, items stay, nothing is pushed, the person is told on the card.

**New on one side.** A Google task with no link becomes a new private item in the linked area (a pull). An item in a linked area with no link becomes a task (a push: insert, then the link row with the id Google answered). Two inserts of one pushed item cannot happen: the outbox row is unique per item and the worker inserts the link in the same transaction as it takes the row's result (a crash between the call and the link leaves a duplicate in Google, never in Todo; the next sync sees the unlinked task and imports it as a new item. The API has no idempotency key, so this window cannot be closed; it is accepted and not tested).

## 3. The sync state per person

`google_connection` (the account and its tokens), `google_list` (per chosen list: `area_id`, `cursor`, next time, failures, state), `google_link` (item and task ids, `synced_hash`, `google_updated`, `closed_at`), `google_outbox` (one row per item that must be looked at, plus delete rows), `google_log` (the newest 200 lines per person; kinds `conflict`, `removed`, `closed`, `error`, `connected`, `skipped`; no titles and no notes).

- **Pull:** per list `GET tasks` with `updatedMin = cursor`, `showCompleted=true&showHidden=true&showDeleted=true`, pages of 100, **at most 10 pages per list and run**, `fields=` with only what is used. The cursor is the largest `updated` seen; a first run has none (reads everything, at most the same 10 pages, more than that is the state `too_big` with a message instead of a half read). Re-reading the boundary task is harmless (the hash). A task that cannot be read (no id, a date that does not parse) is skipped with a log line.
- **Push:** the outbox is worked after the pull in the same run, **one write path** (`GoogleWriter`): an upsert becomes an insert (no link yet) or a patch, a delete a `DELETE`. At most 40 writes per person per run; the rest waits for the next run. An item that changed since the row was queued is read again when the row is worked (the row carries no values).
- **When:** a hosted worker wakes every 30 seconds, takes the person whose `next_sync_at` is due (people one after another, one at a time, never in a burst), and sets the next run to **5 minutes** after a quiet one and **1 minute** after one that wrote something. A push is wanted soon: the trigger that queues an outbox row also pulls the person's `next_sync_at` forward to a minute. The page's "Sync now" is throttled to once per 30 seconds per person.
- **Back-off on errors:** 429/403 rate and 5xx and network errors double the wait from 1 minute up to 1 hour (with jitter); `invalid_grant` or 401 after a refresh sets the connection to `needs_reconnect` and stops everything for that person until they connect again; a refusal (403) of one task marks that outbox row failed with the reason and moves on after 5 tries (the row stays visible in the log, it is not retried forever).
- **Bounds:** 20 chosen lists per person, 2000 linked items per person, response bodies at most 8 MiB, title 200 and note 2000 characters, ids at most 300 characters, control characters (also bidi marks) removed from all text that comes from Google. The text of Google's error answers is never kept (it can carry names); only a fixed class.

## 4. The connection

- **One Google account per person**, and one person per Google account. Google's Tasks scope gives no e-mail or account id and the app asks for no other scope, so the account is recognised by its **lists**: the label is the id of the account's default list (`GET /users/@me/lists/@default`; the reference says `@default` names the default list in requests, but I did not read the `tasklists.get` page itself, so this call is **unconfirmed**; if it fails the label stays empty) and a connect is refused when **any list id of the account is already known to another person** (`google_list` is unique per Google list id across people). Another account for the same person is a disconnect plus a connect; `prompt=consent select_account` is part of the consent.
- **The flow (copied from Calendar, adapted to base 1.3):**
  - `POST /google/connect` (the form of a page; same origin, session, form token): makes a random state (only its hash is stored), a PKCE verifier (S256, kept encrypted in the flow row), the hash of the person's session, and a short-lived **`Lax` flow cookie** (the state, `HttpOnly`) so the browser that began is the one that returns; answers with a page that moves on to Google (`GoOn`).
  - `GET /google/callback`: **outside `/api`**, because the session cookie is `SameSite=Strict` and is not sent on the cross-site navigation from Google. It looks the state up (single use, ten minutes), requires the Lax cookie to equal it, stores the **code** (encrypted) in the flow and moves on to the app (a page of ours that goes on by itself, so the Strict cookie is sent again). Every way out is a redirect into the app; the flow is spent on the first look, also when the browser does not match, Google reports an error or the scope is wrong.
  - `FinishGoogle` (a service under the person's own session): finds **their** flow, **for this session** (the hash), takes the code, exchanges it (PKCE verifier, client secret), checks the granted scope is exactly `tasks`, reads the account label, refuses an account another person holds (and revokes nothing the other person holds: a grant is revoked only when the person holds it), and stores the tokens.
  - The redirect address in Google's console is `https://<address>/google/callback` (and `http://localhost:<port>/google/callback` for tests with a real client).
- **The installation's client** (client id and secret) is entered by an administrator in the app (stored in `google_client`, the secret encrypted); it is not an environment variable (OPS-03).
- **Tokens are encrypted** with the base's `SecretBox` (AES-256-GCM, the key file in the data folder, the row's owner id bound in as associated data: a value of one person does not open as another's). They are never logged, never in a response, never in a URL. The access token lives about an hour and is refreshed one at a time per person; a refused refresh token sets `needs_reconnect`.
- **Revoke:** on **disconnect** the refresh token is revoked at Google (best effort; a failure is no reason to keep the token) and every google row of the person goes (connection, lists, links, outbox); Todo's items and the tasks in Google **stay as they are** (the person can delete the Google copies themself; the card says so). On **deleting a person** a trigger copies their encrypted token into `google_revoke_queue` (no foreign key) and the worker revokes it; the base's `UserStore.DeleteAsync` stays untouched. A blocked person is not read or written.
- **The stand-in** for Google (tests and local runs without any Google account): mapped only when the environment variable `TODO_GOOGLE_STANDIN=1` is set, only in the `Development` environment, answers only to connections from this machine or a private network and 404 under any host but `localhost`, `127.0.0.1`, `::1`, `*.localhost`; refuses to start when a real client is stored; a test reads `docker-compose.yml` and fails if it names the variable.

## 5. What the base should own (C-14)

The connect part is a **stopgap** in this repository, marked in the code with a comment naming the base: the raw doors `begin` and `callback` with the Lax flow cookie and the Strict finish, the flow store, the revoke queue and the encrypted token store of an outside OAuth account. They are the same shape as the hub sign-in (`HubDoors`, `HubFlowStore`) and as Calendar's Google part; a base part "connect an outside account (OAuth 2, PKCE)" would serve todo, calendar and any later app. The base chief is told in the report.

## 6. The services (what the pages will call) and the tests

Services (each one class, Texts for every error code in German and English): `SaveGoogleClient` (administrator; secret encrypted), `FinishGoogle`, `DisconnectGoogle`, `RefreshGoogleLists`, `LinkGoogleList`, `UnlinkGoogleList`, `SyncGoogleNow`, `RestoreSyncRemoval`, `ReadGoogleCard` (the card's data: status, lists, last sync, errors, removed items, the log; never a token). Two raw doors outside `/api`: `POST /google/connect` and `GET /google/callback`; they send the person to `/settings/google?finish=1` (the card shows "Finish connecting", a post under the Strict session) or `/settings/google?google_error=<code>`. None of the services is a tool for an AI (`[NoTool]` with a reason): connecting, linking and disconnecting are the person's own decisions.

Tests (`tests/Todo.Tests`, `GoogleLogicTests`, `GoogleFlowTests`, `GoogleSyncTests`, the last two against PostgreSQL and the stand-in): the flow (state stored as a hash, the Lax cookie, PKCE, the binding to the session, the code and tokens encrypted and bound to their owner, a wrong scope refused and revoked, one account one person, revoke on disconnect and on deleting a person, the stand-in's guards), the mapping and conflicts, no echo, ticks both ways, chores, deletes with the Undo, what never leaves Todo, the bounds, the back-off and the refused token.

## 7. What is built in which slice

This branch: the design, the flow and token store, the stand-in, the worker (pull, outbox, writer), the tests. **Not yet:** the pages (Settings card, the marks on an item; mockup first), moving a subtask to another parent, a page for the removed-by-sync Undo, the choice of the lists as a service (it exists; the page does not).
