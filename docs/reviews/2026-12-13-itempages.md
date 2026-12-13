# Review 2026-12-13: item pages (itempages)

Read-only review. Nothing was built, run or tested; every finding comes from reading the code. `ItemPage.cs` was reviewed as it stood while a builder was changing it (Place from `?from=`, the delete hint).

## Files reviewed

- `src/Todo/Pages/ItemPage.cs`, `ItemFormPages.cs`, `ItemsPage.cs`, `BulkPages.cs`, `LinePages.cs`, `QuickAdd.js`, `TickInPlace.js`
- `src/Todo/Components/AddBar.cs`, `ItemCells.cs`, `Parts.cs`, `RowLabels.cs`, `RowMeta.cs`, `TickInPlace.cs`, `TodayTable.cs`, `TodoBadges.cs`
- Read for context only: `Pages/PostPages.cs` (`Back`), `Service/Bulk.cs`, `Service/Labels.cs`, `Service/Writes.cs` (`Complete`, `TickAsync`), base `PageHost` (ShowAgain), base `RequestChecks.LocalOrNull`.

## What was checked and found sound

- **Open redirects (`from=`, `next=`):** every redirect and every back link in the area goes through `Back.Path` / `Back.To`, which use the base's `RequestChecks.LocalOrNull`. `ItemLinesPage` takes `next` raw from the form (LinePages.cs:73) but only ever passes it on through `Back.To` / `Back.Path`. No open redirect found.
- **Escaping:** all user text (titles, notes, names, labels, areas) is written with `h.Text` or as a `h.T` parameter; the capture vocabulary goes into a `data-` attribute through `h.Set`; `QuickAdd.js` builds text nodes only (`textContent`, `append(text)`). No unescaped HTML found.
- **CSRF / form ids:** all writes are posts through the base's `Form`, `PostButton`, `TickButton`, `MenuItem.Post`; no state change on a get (`PostOnly` pages answer 405). Form ids (`item-form`, `bulk-form`, `later-form`, `line-form`, `capture-form`, `quick-form`, `qa-text`) are unique per page.
- **Permissions:** edit, delete, tick, line and AI controls on the item page are behind `_canWrite`; delete additionally behind `item.Household || _v.Mine`; the services check visibility again. No path found where a person sees or changes another person's private item.
- **No-script path:** ticks, lines, steps, delete, undo, capture and the quick-add sheet are plain forms or `:target`; `TickInPlace.js` falls back to the plain post on any fault.

## Findings

### itempages-1 — broken — the bulk dialog loses its items after a field error

- **Where:** `src/Todo/Pages/BulkPages.cs:76` (Load), `:90` (Again), `:131` (form action)
- **Input → result:** Open "Move" for one or more items, choose "Date" and leave the date field empty, save. `Post` answers `PageResult.Again`; the base then runs `Load` again on the post request. `Load` reads the ids only from the query (`c.Query("id")`), but the form posts to `/items/bulk/move` without a query, so `_ids` is empty. The dialog comes back saying "Chosen: 0" and without any hidden `id` field. Picking a date and saving again posts no ids; `BulkInput.Check` fails on `ids`, a field the dialog does not have, so the person cannot finish the move without closing and starting over. The same holds for any error answer of the area or person dialog.
- **Related:** a get of `/items/bulk/move` with no `id` shows the dialog with "Chosen: 0" instead of leading back.
- **Fix:** keep the ids in one place for both get and post: build the form's action with the ids in its query (as `BulkEntryPage` does at line 54), or let `Load` read the ids from the posted form when the request is a post. With no ids, `Load` redirects to the list with `hint.bulk_none`.
- **Confidence:** high (the base's ShowAgain path was read: `page.Load(pc)` then render).

### itempages-2 — concept — Move from an item's page leaves the item and drops the list's filters

- **Where:** `src/Todo/Pages/ItemPage.cs:64`, `src/Todo/Pages/BulkPages.cs:43, 92, 99, 130, 132`
- **Input → result:** On an item's page tap "Move", then either cancel (without script) or save. Both lead to `/items`: the close link and the Cancel button are fixed to `/items`, and every success redirect of `BulkPage` and the `done` branch of `BulkEntryPage` is fixed to `/items`. The person who opened the item from Today lands on All. A person on All with a filter, a search or a sort who moves, re-areas, assigns or bulk-completes rows lands on the unfiltered list, while delete (line 50) does keep the place through `next`.
- **Fix:** carry `next` through the bulk flow like delete does: `BulkEntryPage` passes it on in the redirect to the question, the item page's Move link adds it, `BulkPage` puts it in a hidden field and uses `Back.Path(next, "/items")` for close, cancel and the success redirects.
- **Confidence:** high for the code path; medium that the owner wants the place kept in every case.

### itempages-3 — concept — the list's row menu offers what the item's page rules out

- **Where:** `src/Todo/Pages/ItemsPage.cs:139-147` against `src/Todo/Pages/ItemPage.cs:44-45`
- **Input → result (delete):** A private item of another person that is only shared with me shows no Delete on its own page (`item.Household || _v.Mine`). In All, the same row's menu and the selection bar offer Delete. `BulkDelete` skips it by rule, `Changed` is 0, and `BulkEntryPage` (BulkPages.cs:51) redirects with no hint at all: the person taps Delete and nothing happens, with no word why. In a mixed selection the skipped rows are not mentioned either (`BulkResult` carries the skipped count, the page ignores it).
- **Input → result (done earlier):** the item page offers "Done earlier" only for an open chore; the row menu offers it for every row (a checklist, a project, a paused or already done item). What the post then does for those was not traced to the end.
- **Fix:** one rule for both places. The row needs to know what the page knows (`ItemRow` has no "mine" flag): add it to the list's read and build the row menu per row from the same conditions as the page, ideally one shared function that both pages call. When a bulk delete skips rows, say so in the hint ("2 deleted, 1 not yours").
- **Confidence:** high for delete; medium for "done earlier".

### itempages-4 — broken — the late count in the head of All counts only the rows shown

- **Where:** `src/Todo/Pages/ItemsPage.cs:198-207`
- **Input → result:** The head says "{n} items · {late} late". `n` is the count of all items (`_list.Counts`), `late` is counted over the up to 50 rows of the current page. With more than 50 items sorted by title, or on a second page, or with more than 50 late items, the line says for example "120 items · 0 late" while late items exist on another page. Under a filter the same number stands beside "{shown} of {n}".
- **Fix:** let `ListItems` return the late count with its other counts (same statement, same filter), and show that.
- **Confidence:** high for the code; medium on how often a household has more than 50 rows.

### itempages-5 — broken — a new item is saved before its labels; a label error leaves it behind

- **Where:** `src/Todo/Pages/ItemFormPages.cs:44-47` (new), `:89-91` (edit)
- **Input → result:** `SaveItem` and `SetItemLabels` are two service calls, so two transactions. If the labels are refused (a label removed on another device while the form was open, or more than 20), the new item already exists; the person sees an error on the form, saves again, and has the item twice. On edit, the item's fields are saved and its version raised while the form shows an error; saving again then answers 409.
- **Fix:** one write: `SaveItem` takes the chosen labels in `ItemInput` and calls `Labels.SetAsync` in its own transaction (the logic already takes the transaction).
- **Confidence:** medium (the path is real; it needs a rare concurrent change to trigger).

### itempages-6 — concept — adding on All (phone) leads away to Today

- **Where:** `src/Todo/Pages/ItemsPage.cs:181`
- **Input → result:** On a phone in All, perhaps with a filter, add an item through the add bar. The sheet posts `next=/`, so the person lands on Today, not on the list they were in; All also never reads `?added=`, so it could not show the "added" line. An item without a day added from All then shows nowhere on the page the person lands on apart from that one line.
- **Fix:** pass `_here` as `next` and let `ItemsPage` show the captured line the way Today does (shared code, not a second copy), or record in `docs/DECISIONS.md` that All sends captures to Today on purpose.
- **Confidence:** low (may be a decision; none was found next to the code).

### itempages-7 — dead — unused code

- `src/Todo/Pages/ItemsPage.cs:85-97` `ItemsPage.State`: no caller in the repository.
- `src/Todo/Components/ItemCells.cs:11-22` `KindKey`, `KindIcon`, `KindBadge`: `KindBadge` has no caller, the other two are used only by it.
- `src/Todo/Components/Parts.cs:44` `Bits.MonthKeys`: no use.
- `src/Todo/Components/TodayTable.cs:76` the `if (!r.Item.Google)` branch of `Origin`: its one caller (line 43) calls it only when `Google` is true.
- `src/Todo/Pages/ItemPage.cs:97` the parameter `note` of `PeopleRows.Person`: always null, never read.
- `src/Todo/Pages/QuickAdd.js:37` the parameter `today` of `dayOf` (and the `new Date()` passed at line 117): never read.
- **Fix:** remove them.
- **Confidence:** high (grep over `src/`; tests outside `src/` were not searched for `ItemsPage.State`).

### itempages-8 — dup — the same row and choices written twice

- `src/Todo/Pages/ItemPage.cs:157-159` and `src/Todo/Pages/LinePages.cs:43-44`: the tick of a project's step (untick through the completion, tick with a new `cid`) is the same code in `StepsTable` and in `Lines`. Since a project always uses `StepsTable` (ItemPage.cs:74), the `project` branches of `Lines` (LinePages.cs:19, 23, 40-45, 49) are never reached and can go, which also removes the copy.
- `src/Todo/Pages/ItemFormPages.cs:119` and `src/Todo/Pages/BulkPages.cs:65`: the five `DayChoices` are declared twice; a new day button would have to be added in both.
- `src/Todo/Pages/ItemsPage.cs:52-72` and `src/Todo/Components/TodayTable.cs:27-45`: the title cell (ring, link with `from`, rule mark, chips, meta line) is written twice with small differences.
- **Fix:** one `DayChoices` (in `DayChoice`), drop the dead project branches of `Lines`, and one writer for the title cell that both tables call.
- **Confidence:** high for the first two; medium for the third (the two cells differ in a few facts on purpose).

## Not found

No finding on SQL (the area builds none), file paths, outbound calls or secrets. No phone fault could be shown from markup alone; the layout rules are in `app.css`, which is outside this area, and nothing was rendered.

## Verdicts (verifier)

Read-only; nothing built or run. Line numbers as the files stood at verification.

- itempages-1: CONFIRMED — "Date" with an empty field answers `PageResult.Again` (BulkPages.cs:90); the base's ShowAgain runs `page.Load` on the post request (base/src/Base.Ui/PageHost.cs:464-466); `Load` reads ids only from the query (BulkPages.cs:76, `PageContext.Query` has no form fallback, base/src/Base.Ui/Page.cs:182-187), the form's action carries none (BulkPages.cs:131), so no hidden `id` is written (BulkPages.cs:105) and the next post fails `BulkInput.Check` on `ids` (Service/Bulk.cs:15-19). No test covers it.
- itempages-2: OWNER — the path is as described (Move link without `next` ItemPage.cs:64; close, cancel and every success fixed to `/items`, BulkPages.cs:43, 92, 99, 130, 132; only delete uses `next`, BulkPages.cs:50); no decision found in docs/DECISIONS.md. Choice: should bulk acts and Move lead back to where the person was (item page, filtered list) or always to All.
- itempages-3: CONFIRMED (delete part) — the row menu and selection offer Delete for every row (ItemsPage.cs:139-151, `ItemRow` has no "mine" flag, Data/Records.cs:25); `ItemBin.DeleteAsync` skips a private item of another owner (Service/ItemBin.cs:24); `Changed == 0` redirects without a hint and the skipped count is never shown (BulkPages.cs:51). The "done earlier" part is only confirmed as an offer on every row (ItemsPage.cs:145 against ItemPage.cs:44); what the post does there was not traced, so that part stays unproven.
- itempages-4: CONFIRMED — `late` is counted over `_list.Items.Items`, the page's rows (ItemsPage.cs:200-201), which `ListItems` cuts to `Limit = 50` (Service/Reads.cs:161, 223, 244), while `n` is the count of all (ItemsPage.cs:202). Decision F33 (docs/DECISIONS.md:170) covers only "{shown} of {n}", not the late number.
- itempages-5: CONFIRMED (new item) / REFUTED (the 409 on edit) — each `c.Run` commits on its own (base/src/Base.Service/RequestScope.cs:229); `Labels.SetAsync` answers an error with a field (Service/Labels.cs:162, 168, 175), so `PageResult.From` shows the new form again (ItemFormPages.cs:47) with the item already saved and no idempotency key in the post: saving again makes a second item. On edit the fields are saved before the label error (ItemFormPages.cs:89-91), but the shown-again form is loaded anew and its hidden `version` is the page's own fresh value, not the posted one (ItemFormPages.cs:285, base/src/Base.Ui/Components.cs:161-167), so the next save is not a 409.
- itempages-6: OWNER — All passes `"/"` to the add bar (ItemsPage.cs:181), `/capture` leads to `next` with `?added=` (LinePages.cs:137-138), and only Today reads `added` (TodayPage.cs:45). The decisions on the add bar of All (docs/DECISIONS.md:170, 192) do not say where it lands. Choice: a capture from All stays on All (with the captured line) or goes to Today.
- itempages-7: CONFIRMED — no caller in `src/` or `tests/` for `ItemsPage.State` (ItemsPage.cs:86), `KindBadge`/`KindKey`/`KindIcon` (ItemCells.cs:11-20, only each other), `Bits.MonthKeys` (Parts.cs:44); `Origin` is called only under `item.Google` (TodayTable.cs:43, 78); `note` of `PeopleRows.Person` is null at both calls and never read (ItemPage.cs:97, 123, 125); `today` of `dayOf` is never read (QuickAdd.js:37, 117).
- itempages-8: CONFIRMED — `Lines` is built only for a non-project (ItemPage.cs:74), so its `project` branches are unreachable (LinePages.cs:19, 23, 40-45, 49); `DayChoices` is declared twice with the same five entries (ItemFormPages.cs:119, BulkPages.cs:65); the title cell is written twice (ItemsPage.cs:52-72, TodayTable.cs:27-45) with real differences, so that third point is a matter of taste, not a fault.

No new security fault seen.
