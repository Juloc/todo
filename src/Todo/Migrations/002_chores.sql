-- Milestone 1: chores with their history (docs/ARCHITECTURE.md, section 3). The example list of the start app goes.
drop table items;

-- the areas of a person (kitchen, bathroom, garden)
create table area (
  id         uuid primary key,
  user_id    uuid not null references users (id) on delete cascade,
  name       text not null,
  icon       text not null default 'home',
  cat        smallint not null default 0 check (cat between 0 and 9),
  created_at timestamptz not null default now(),
  unique (user_id, id)                                -- the target of chore's key with its owner: a chore never points at another person's area
);
create unique index area_name_idx on area (user_id, lower(name));

-- a chore that comes back; its due day is derived from the rule and the history, never stored
create table chore (
  id         uuid primary key,
  user_id    uuid not null references users (id) on delete cascade,
  area_id    uuid,
  name       text not null,
  note       text not null default '',
  rule_kind  text not null check (rule_kind in ('after', 'every', 'weekdays')),
  rule_n     smallint not null default 1 check (rule_n between 1 and 365),
  rule_unit  text not null default 'day' check (rule_unit in ('day', 'week', 'month')),
  rule_days  smallint not null default 0 check (rule_days between 0 and 127),
  starts_on  date not null,
  paused     boolean not null default false,
  minutes    smallint check (minutes between 1 and 600),
  version    int not null default 1,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  foreign key (user_id, area_id) references area (user_id, id) on delete set null (area_id),
  check (rule_kind <> 'weekdays' or rule_days > 0)
);
create index chore_user_idx on chore (user_id, id);
create index chore_area_idx on chore (area_id);

-- the history: every completion, the only source of the statistics; it is part of its chore (seen and removed by the chore's owner).
-- The page makes the id (UUID v7), so a request sent twice makes one completion.
create table completion (
  id         uuid primary key,
  chore_id   uuid not null references chore (id) on delete cascade,
  user_id    uuid references users (id) on delete set null,   -- who did it; a deleted account leaves the history of the chore as it is
  done_on    date not null,
  done_at    timestamptz not null,
  entered_at timestamptz not null default now(),
  due_on     date,
  source     text not null default 'tap' check (source in ('tap', 'later', 'calendar')),
  note       text not null default '' check (length(note) <= 500)
);
create index completion_chore_idx on completion (chore_id, done_on desc, done_at desc);
create index completion_user_idx on completion (user_id);
