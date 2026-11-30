-- A removed completion waits here for a few minutes, so its undo puts back exactly the same row (docs/ARCHITECTURE.md, section 3).
-- The undo sends no body: nobody can write a made-up history through it. Old rows are swept at every removal and restore.
create table completion_trash (
  id         uuid primary key,
  chore_id   uuid not null references chore (id) on delete cascade,
  user_id    uuid references users (id) on delete set null,
  done_on    date not null,
  done_at    timestamptz not null,
  entered_at timestamptz not null,
  due_on     date,
  source     text not null,
  note       text not null,
  removed_at timestamptz not null
);
create index completion_trash_chore_idx on completion_trash (chore_id);
