# Decisions

Small decisions, one sentence each with its reason (C-11).

- 2026-12-01: **Household items and DATA-03.** A household item belongs to no person (`owner_id` null); every statement reads and writes items under one visibility condition (the household's, the person's own, or shared with them), and a statement that writes a private item names its owner. Reason: one installation is one household (owner, 2026-12-01), so the household is the owner of its items; to be confirmed in the architecture review.
- 2026-12-01: **Start fresh on base 1.0** instead of migrating 0.2.1 (owner). Only the pure rule and statistics code and their tests are carried over, because they are tested and do not depend on the base.
- 2026-12-01: any member may make a household item private or delete it with its history (owner); only its owner makes a private item the household's.
- 2026-12-01: **A task without a day ("some time") is not on Today**, only under All. Reason: Today shows what is due on a day; an undated task would stand there every day and hide what is due.
- 2026-12-01: **Today shows at most 50 open rows** (and reads at most 2000 open items), with a notice when there are more; all of them are under All. Reason: a row with its form costs about 1 kB, and a page stays under 100 kB (PERF-04).
- 2026-12-01: **A past day shows only what was done on it**; the due days are derived from the history as it stands now, so a past day's "due" cannot be told again.
- 2026-12-01: **The form hides the fields of the other kinds with CSS (`:has`)**, no script; without it every field shows and works (PAGE-01). Size and note stand under "More".
- 2026-12-01: **The tick row and the short date are stopgaps until base 1.0.2** (CODE-07): base's `TickButton` cannot name the row in its label nor take back a done row, and its writer has no "Sun 22 Nov"; both come in 1.0.2.
- 2026-12-02: **todo follows the base's look, not its own B2** (owner: "Keep it", after seeing todo unchanged in Lavender crisp on base 1.1.0). Reason: one look for the family; todo's own parts are only the day strip and the week squares, in tokens.
- 2026-12-02: **"Undo" is a link to a page that asks and posts**, not a link that acts. Reason: the base's hint link is a GET, and a GET never changes anything (SEC-04).
- 2026-12-02: base 1.1.0 named the person menu's connect page with the text `ask.title` (only the start app has it), which broke every page for an administrator; todo added the text as a stopgap until base 1.1.1, which fixed it, and removed it.
- 2026-12-03: **Todo's tools are six, and only two write** (end-to-end run of the AI app's door with JulOS and todo). `add_item` has its own short input (a title, everything else optional, private unless `household` is true) beside the form's `SaveItem` because a model cannot fill a form's version and rule fields; both come to `Items.CreateAsync`. `complete` keeps the page's `completionId` (a UUID the caller makes), so the same call twice is one completion. Edit, delete, removing a completion and every area service are `NoTool`: the person does that on the page. The scope `tools` is the only wiring (`Connect`).
