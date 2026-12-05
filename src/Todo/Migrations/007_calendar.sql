-- Milestone 4, calendar (docs/ARCHITECTURE.md, section 9). Adds only: nothing that was there is changed or dropped.

-- what calendar plans with (calendar 0.2.0 had them on its own task): 1 first, 2 normal, 3 last (as calendar sorts); the part size and "splittable" say how a long item may be cut;
-- not_before is the earliest day it may be planned; imported_from keeps calendar's id of an imported task, so a second import changes nothing
alter table item add column priority smallint not null default 2 check (priority between 1 and 3);
alter table item add column min_part_minutes smallint check (min_part_minutes between 1 and 600);
alter table item add column splittable boolean not null default false;
alter table item add column not_before date;
alter table item add column imported_from text check (length(imported_from) <= 80);
alter table item add constraint item_part_fits check (min_part_minutes is null or (minutes is not null and min_part_minutes <= minutes));
create unique index item_imported_from on item (imported_from) where imported_from is not null;

-- the person's switch "Plan my items in the calendar": a row is "on", no row is "off" (the default). Gone with the account.
create table person_plan (
  user_id  uuid primary key references users (id) on delete cascade,
  since    timestamptz not null default now()
);

-- the change sequence behind the cursor of GET /api/v1/plannable: one row per change of an item (its id only, never a value). A step of a project names its project too, so the next step is read again.
-- reset: a change that can take an item away from a person without a row of its own (a sharing, a new owner): calendar then reads everything again (410 cursor_expired).
-- A cursor older than the newest 10 000 rows is expired by the reader; the rows are trimmed only beyond twice that (every 200th insert), so a cursor that is still valid never has lost a row. at is the moment of the insert (clock_timestamp), so a reader can leave out the last seconds: a transaction that took its number but has not
-- committed yet must not be skipped for good (the reader hands out a cursor that is a few seconds behind; what it reads twice, calendar writes twice).
create table plan_change (
  seq      bigint generated always as identity primary key,
  item_id  uuid not null,
  reset    boolean not null default false,
  at       timestamptz not null default clock_timestamp()
);

create function plan_log(item uuid, forced boolean) returns void language plpgsql as $$
declare
  s bigint;
begin
  insert into plan_change (item_id, reset) values (item, forced) returning seq into s;
  if s % 200 = 0 then delete from plan_change where seq <= s - 20000; end if;
end $$;

create function plan_item_changed() returns trigger language plpgsql as $$
begin
  if tg_op = 'DELETE' then
    perform plan_log(old.id, false);
    if old.parent_id is not null then perform plan_log(old.parent_id, false); end if;
    return null;
  end if;
  perform plan_log(new.id, tg_op = 'UPDATE' and (old.owner_id is distinct from new.owner_id or old.parent_id is distinct from new.parent_id));
  if new.parent_id is not null then perform plan_log(new.parent_id, false); end if;
  return null;
end $$;
create trigger plan_item_after after insert or update or delete on item for each row execute function plan_item_changed();

-- a completion changes the due day of a chore and the state of a task: the item is read again (its own update follows in every service, this is the safety net)
create function plan_completion_changed() returns trigger language plpgsql as $$
begin
  perform plan_log(case when tg_op = 'DELETE' then old.item_id else new.item_id end, false);
  return null;
end $$;
create trigger plan_completion_after after insert or delete on completion for each row execute function plan_completion_changed();

-- a sharing changes who sees an item
create function plan_share_changed() returns trigger language plpgsql as $$
begin
  perform plan_log(case when tg_op = 'DELETE' then old.item_id else new.item_id end, true);
  return null;
end $$;
create trigger plan_share_after after insert or delete on item_share for each row execute function plan_share_changed();

-- an area that is renamed: the items in it are read again (a deleted area sets item.area_id to null, which is an update of the item)
create function plan_area_renamed() returns trigger language plpgsql as $$
begin
  if new.name is distinct from old.name then
    perform plan_log(i.id, false) from item i where i.area_id = new.id;
  end if;
  return null;
end $$;
create trigger plan_area_after after update on area for each row execute function plan_area_renamed();

-- the file of calendar's export while an administrator looks at its preview (the page that imports it never posts the file twice; the file itself is checked again at the import).
-- One per administrator, one day at most; gone with the account.
create table calendar_import (
  id          uuid primary key,
  user_id     uuid not null references users (id) on delete cascade,
  body        text not null check (length(body) <= 1048576),
  created_at  timestamptz not null default now()
);
create index calendar_import_user on calendar_import (user_id);
