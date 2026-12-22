-- The slot calendar planned an item into (docs/ARCHITECTURE.md, section 9): one row per item, occurrence and person. Adds only.
-- occurrence is the door's own word: the due day of a chore's open occurrence ('2026-12-07'), or '-' for a task and a step (a text, so it is part of the key).
-- Only a time span is kept, never what is in the calendar. Gone with the item and with the person.
create table plan_slot (
  item_id    uuid not null references item (id) on delete cascade,
  occurrence text not null check (occurrence = '-' or occurrence ~ '^\d{4}-\d{2}-\d{2}$'),
  user_id    uuid not null references users (id) on delete cascade,
  start_at   timestamptz not null,
  end_at     timestamptz not null,
  updated_at timestamptz not null default now(),
  primary key (item_id, occurrence, user_id),
  check (end_at > start_at and end_at - start_at <= interval '24 hours')
);
create index plan_slot_user on plan_slot (user_id);

-- The one place a slot is cleared by what happens to the item (the same transaction as the change, whatever service or page made it): the item is done, dropped or in the bin, or its due day
-- (or the rule that makes it) is a new one; a step's slot goes with its project's bin. A tick of a chore settles one occurrence: that occurrence's slot goes (and a task's).
create function plan_slot_item_changed() returns trigger language plpgsql as $$
begin
  if (new.state is distinct from old.state and new.state <> 'open')
     or (new.deleted_at is not null and old.deleted_at is null)
     or new.due_on is distinct from old.due_on or new.starts_on is distinct from old.starts_on
     or new.rule_kind is distinct from old.rule_kind or new.rule_n is distinct from old.rule_n
     or new.rule_unit is distinct from old.rule_unit or new.rule_days is distinct from old.rule_days then
    delete from plan_slot where item_id = new.id or item_id in (select k.id from item k where k.parent_id = new.id and new.deleted_at is not null and old.deleted_at is null);
  end if;
  return null;
end $$;
create trigger plan_slot_item_after after update on item for each row execute function plan_slot_item_changed();

create function plan_slot_completion_added() returns trigger language plpgsql as $$
begin
  delete from plan_slot where item_id = new.item_id and (occurrence = '-' or occurrence = coalesce(new.due_on::text, '-'));
  return null;
end $$;
create trigger plan_slot_completion_after after insert on completion for each row execute function plan_slot_completion_added();
