-- "Aufräumen" (docs/ARCHITECTURE.md, section 3): what a tidy changed, so an act or the whole run can be taken back. No title or note is copied: only the four day fields as they were, the completion a "done" made and the version
-- the act left the item at. Adds only.
create table tidy_run (
  id         uuid primary key,                    -- made by the page: the same post twice is the same run
  user_id    uuid not null references users (id) on delete cascade,
  started_at timestamptz not null,
  last_at    timestamptz not null
);
create index tidy_run_user on tidy_run (user_id, last_at desc);

create table tidy_step (
  run_id        uuid not null references tidy_run (id) on delete cascade,
  act           int not null,
  item_id       uuid not null references item (id) on delete cascade,
  what          text not null check (what in ('today', 'monday', 'noday', 'done')),
  due_on        date,
  starts_on     date,
  not_before    date,
  due_time      time,
  completion_id uuid,
  after_version int not null,
  undone_at     timestamptz,
  primary key (run_id, act, item_id)
);
create index tidy_step_item on tidy_step (item_id);
