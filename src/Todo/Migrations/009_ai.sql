-- Milestone 5, the AI (docs/ARCHITECTURE.md, section 13). Adds only: nothing that was there is changed or dropped.

-- a person's own switches: a row holds them, no row means both on. The AI itself (on or off, the daily limit) is the base's and the hub's; these two only choose which of todo's features use it.
create table person_ai (
  user_id uuid primary key references users (id) on delete cascade,
  suggest boolean not null default true,   -- an area and a size are proposed for a new item that has none
  weekly  boolean not null default true    -- the weekly card on Today
);

-- the weekly card: one row per person and week (the Monday), made once, so a restart or a second round never makes it twice. An empty card is a card too (nothing was lying around).
create table ai_week_card (
  user_id    uuid not null references users (id) on delete cascade,
  week_start date not null,
  made_at    timestamptz not null default now(),
  primary key (user_id, week_start)
);

-- what the card points at: chosen by plain rules, the hint is the AI's one short sentence (null when it gave none). state: open, or what the person did (today, later, dropped = archived, can be put back).
create table ai_week_entry (
  id         uuid primary key,
  user_id    uuid not null,
  week_start date not null,
  item_id    uuid not null references item (id) on delete cascade,
  reason     text not null check (reason in ('late', 'lying')),
  days       int  not null check (days >= 0),
  hint       text check (hint is null or length(hint) <= 200),
  position   smallint not null,
  state      text not null default 'open' check (state in ('open', 'today', 'later', 'dropped')),
  foreign key (user_id, week_start) references ai_week_card (user_id, week_start) on delete cascade,
  unique (user_id, week_start, item_id)
);
