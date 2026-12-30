-- What a bulk act changed, so that its one notice can take it back (move to a day, give to a person, area). "at" is the act's moment (to the millisecond, it travels in the Undo's address),
-- "version" the item's version after the act: an item that changed since is left alone. Kept for a day.
create table bulk_before (
  user_id     uuid not null references users (id) on delete cascade,
  at          timestamptz not null,
  item_id     uuid not null references item (id) on delete cascade,
  version     int not null,
  due_on      date,
  starts_on   date,
  not_before  date,
  due_time    time,
  area_id     uuid,
  assignee_id uuid,
  rotation    uuid[] not null default '{}',
  primary key (user_id, at, item_id)
);
