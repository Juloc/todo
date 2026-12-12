-- Items an app delivered through the door (docs/ARCHITECTURE.md, section 9; docs/PLAN-daily-use.md, slice F). Adds only.
-- One row per (app, ref): the connected app as the door knows it (the id of its row in the base's connected_apps, one row per origin, so it survives a new key) and the app's own reference (calendar's task id).
-- It makes "POST /api/v1/items" idempotent: the same (app, ref) again is the same item. The unique key is also what ends a race of two equal calls with one item. An item that goes takes its row with it.
create table delivered (
  app_id     uuid not null,
  ref        text not null check (length(ref) between 1 and 100),
  item_id    uuid not null references item (id) on delete cascade,
  created_at timestamptz not null default now(),
  primary key (app_id, ref)
);
create index delivered_item on delivered (item_id);
