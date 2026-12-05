-- Milestone 2, the family (docs/ARCHITECTURE.md, section 3). Adds only: 0.6.1 is live, so nothing that exists is changed or dropped.

-- a private item shared with chosen people: they see, tick and edit it; only its owner deletes it or changes its sharing
create table item_share (
  item_id uuid not null references item (id) on delete cascade,
  user_id uuid not null references users (id) on delete cascade,
  primary key (item_id, user_id)
);
create index item_share_user on item_share (user_id);

-- an item given to one person (it stands on their Today); a deleted account leaves it unassigned
alter table item add column assignee_id uuid references users (id) on delete set null;

-- a chore that rotates: the people in their fixed order; whoever did it least (and is not away) is next
create table item_rotation (
  item_id uuid not null references item (id) on delete cascade,
  user_id uuid not null references users (id) on delete cascade,
  sort    int  not null default 0,
  primary key (item_id, user_id)
);

-- a person who is away is skipped by every rotation on these days (any adult may mark any adult away)
create table person_away (
  id      uuid primary key,
  user_id uuid not null references users (id) on delete cascade,
  from_on date not null,
  to_on   date not null,
  check (from_on <= to_on)
);
create index person_away_user on person_away (user_id, to_on);
