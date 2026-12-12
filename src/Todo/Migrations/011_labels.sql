-- labels (docs/ARCHITECTURE.md, section 3; docs/PLAN-daily-use.md, slice D). Plain additions, nothing is dropped.

-- a label: the household's (no owner) or one person's; colour is the index of one of the base's ten category colours (--cat-0 .. --cat-9)
create table label (
  id         uuid primary key,
  owner_id   uuid references users (id) on delete cascade,   -- null: a household label
  name       text not null check (length(name) between 1 and 40),
  colour     smallint not null default 0 check (colour between 0 and 9),
  created_at timestamptz not null default now()
);
create unique index label_name on label (coalesce(owner_id, '00000000-0000-0000-0000-000000000000'), lower(name));

-- the labels of an item; a label that goes takes its links with it, an item that goes too
create table item_label (
  item_id  uuid not null references item (id) on delete cascade,
  label_id uuid not null references label (id) on delete cascade,
  primary key (item_id, label_id)
);
create index item_label_label on item_label (label_id);
