-- The switch per linked Google list "the AI may write here" (docs/GOOGLE-SYNC.md, section 10). Off until the person sets it on the page; an unlink sets it back. Adds only.
alter table google_list add column ai_write boolean not null default false;

-- What a writing tool of the AI touched at Google, noted in ONE place whichever service made the change. The tool sets todo.tool = on in its transaction (ToolWrite); a page and the sync never do, so for them the triggers below do not even run.
-- The notes stand in the transaction's own setting todo.touched and are gone with it: 'a<item>' an item of a list that is not opened is added or changed, 'b<item>' a task would be deleted at Google (or an item leaves a list that is not opened).
create function google_tool_note(kind text, item uuid) returns void language plpgsql as $$
declare
  noted text := coalesce(current_setting('todo.touched', true), '');
  one text := kind || item::text || ' ';
begin
  if item is not null and position(one in noted) = 0 then perform set_config('todo.touched', noted || one, true); end if;
end $$;

-- the linked list that holds the item and is not opened for the AI, or null; a line or a step belongs to its parent's list. The list is the owner's: another person an item is shared with does not open it
create function google_closed_list(i item) returns uuid language plpgsql stable as $$
declare
  found_list uuid;
begin
  if i.parent_id is not null then
    select * into i from item where id = i.parent_id;
    if not found then return null; end if;
  end if;
  if i.owner_id is null or i.area_id is null or i.state = 'dropped' or i.deleted_at is not null then return null; end if;
  select l.id into found_list from google_list l where l.area_id = i.area_id and l.user_id = i.owner_id and l.chosen and not l.ai_write;
  return found_list;
end $$;

create function google_tool_item() returns trigger language plpgsql as $$
declare
  was uuid;
  is_now uuid;
begin
  if tg_op <> 'INSERT' then was := google_closed_list(old); end if;
  if tg_op <> 'DELETE' then is_now := google_closed_list(new); end if;
  if tg_op = 'DELETE' then
    if was is not null then perform google_tool_note(case when old.parent_id is null then 'b' else 'a' end, coalesce(old.parent_id, old.id)); end if;
  elsif was is not null and was is distinct from is_now then perform google_tool_note('b', coalesce(new.parent_id, new.id));
  elsif is_now is not null then perform google_tool_note('a', coalesce(new.parent_id, new.id));
  end if;
  return null;
end $$;
create trigger google_tool_item_after after insert or update or delete on item for each row when (current_setting('todo.tool', true) = 'on') execute function google_tool_item();

-- labels stay in Todo, but they are a change of the item; a label that is deleted takes its rows with it, which is no change of an item
create function google_tool_label() returns trigger language plpgsql as $$
declare
  marked uuid := case when tg_op = 'DELETE' then old.item_id else new.item_id end;
  i item;
begin
  if tg_op = 'DELETE' and not exists (select 1 from label where id = old.label_id) then return null; end if;
  select * into i from item where id = marked;
  if found and google_closed_list(i) is not null then perform google_tool_note('a', coalesce(i.parent_id, i.id)); end if;
  return null;
end $$;
create trigger google_tool_label_after after insert or delete on item_label for each row when (current_setting('todo.tool', true) = 'on') execute function google_tool_label();

-- every delete at Google goes through the outbox, so this one sees them all, also in a list that is opened (the link still stands when its delete is queued)
create function google_tool_delete() returns trigger language plpgsql as $$
begin
  perform google_tool_note('b', (select coalesce(i.parent_id, i.id) from google_link k join item i on i.id = k.item_id where k.list_id = new.list_id and k.google_id = new.google_id));
  return null;
end $$;
create trigger google_tool_delete_after after insert on google_outbox for each row when (new.op = 'delete' and current_setting('todo.tool', true) = 'on') execute function google_tool_delete();
