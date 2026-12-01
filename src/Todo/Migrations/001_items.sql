-- todo on base 1.0 (docs/ARCHITECTURE.md, section 3). The people and their sessions come from the accounts' migrations, which run before this one.

-- an area: the household's (no owner) or one person's
create table area (
  id         uuid primary key,
  owner_id   uuid references users (id) on delete cascade,   -- null: a household area
  name       text not null check (length(name) between 1 and 60),
  icon       text not null default 'home',                    -- a name of the base's icon file
  sort       int  not null default 0,
  created_at timestamptz not null default now()
);
create unique index area_name on area (coalesce(owner_id, '00000000-0000-0000-0000-000000000000'), lower(name));

-- every thing to do is one item with options: it comes back (a rule), happens once (maybe on a day), and is the household's or private
create table item (
  id         uuid primary key,
  owner_id   uuid references users (id) on delete cascade,   -- null: the household's
  area_id    uuid references area (id) on delete set null,
  parent_id  uuid references item (id) on delete cascade,    -- milestone 3: a step of a project, a line of a checklist
  holds      text check (holds in ('checklist', 'project')), -- milestone 3: this item holds others
  position   int,                                            -- milestone 3: order of a project's steps
  title      text not null check (length(title) between 1 and 200),
  note       text not null default '' check (length(note) <= 2000),
  rule_kind  text check (rule_kind in ('after', 'every', 'weekdays')),
  rule_n     smallint check (rule_n between 1 and 365),
  rule_unit  text check (rule_unit in ('day', 'week', 'month')),
  rule_days  smallint check (rule_days between 0 and 127),   -- weekdays as bits, Monday = 1 … Sunday = 64
  starts_on  date,                                           -- first due day; anchor of a rhythm
  due_on     date,                                           -- a one-off item's day
  minutes    smallint check (minutes between 1 and 600),     -- its size, for calendar (optional)
  state      text not null default 'open' check (state in ('open', 'done', 'dropped')),
  paused     boolean not null default false,
  version    int not null default 1,                         -- +1 on every change of the item or its history
  created_by uuid references users (id) on delete set null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  check ((rule_kind is null) or (starts_on is not null and rule_n is not null)),
  check (rule_kind is null or due_on is null),
  check (rule_kind <> 'weekdays' or rule_days > 0)
);
create index item_owner_open on item (owner_id, state) where parent_id is null;
create index item_title on item (lower(title), id);

-- every completion: the only source of the numbers (scope rule 2)
create table completion (
  id         uuid primary key,                               -- made by the page: the same post twice makes one
  item_id    uuid not null references item (id) on delete cascade,
  done_by    uuid references users (id) on delete set null,  -- who did it; a deleted account keeps the history
  done_on    date not null,                                  -- the local day of the person who ticked it
  done_at    timestamptz not null,
  entered_at timestamptz not null default now(),
  due_on     date,                                           -- the due day it settled
  source     text not null check (source in ('tap', 'later', 'calendar'))
);
create index completion_item on completion (item_id, done_on desc);
create index completion_day on completion (done_on);

-- a removed completion waits 10 minutes for its undo
create table completion_trash (
  like completion including all,                             -- copies columns and checks, NOT foreign keys:
  removed_by uuid not null references users (id) on delete cascade,
  removed_at timestamptz not null default now(),
  foreign key (item_id) references item (id) on delete cascade   -- written by hand, so a deleted item takes its trash with it
);
