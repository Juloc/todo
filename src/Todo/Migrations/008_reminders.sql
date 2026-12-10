-- Milestone 3, reminders through the hub (docs/ARCHITECTURE.md, section 10). Adds only: nothing that was there is changed or dropped.

-- an item that never sends a reminder, whoever it is for
alter table item add column no_reminder boolean not null default false;

-- a person's own choice: a row holds it, no row means the defaults (on, 07:30). at_minute is the minute of the day in the installation's zone.
create table person_reminder (
  user_id   uuid primary key references users (id) on delete cascade,
  enabled   boolean  not null default true,
  at_minute smallint not null default 450 check (at_minute between 0 and 1439)
);

-- what was sent, so a restart never sends twice: one row per person, item, kind and occurrence. kind 'due': occurrence is the day it was due (today). kind 'turn': occurrence is the day of the tick
-- that gave the turn to the person. The row is written in the transaction that queues the message (HubMessages.QueueAsync), so it exists exactly when the message does.
create table reminder_sent (
  user_id    uuid not null references users (id) on delete cascade,
  item_id    uuid not null references item (id) on delete cascade,
  kind       text not null check (kind in ('due', 'turn')),
  occurrence date not null,
  sent_at    timestamptz not null default now(),
  primary key (user_id, item_id, kind, occurrence)
);
create index reminder_sent_at on reminder_sent (sent_at);
