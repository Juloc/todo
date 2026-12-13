-- The AI was asked once for an area and a size of an item (the automatic ask after a save, ?auto=1), remembered per person and item so a reload never asks again. Adds only.
create table ai_fill_asked (
  item_id  uuid not null references item (id) on delete cascade,
  user_id  uuid not null references users (id) on delete cascade,
  asked_at timestamptz not null default now(),
  primary key (item_id, user_id)
);
