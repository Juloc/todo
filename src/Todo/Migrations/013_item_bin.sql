-- The bin for items (decision 484): a deleted item stays 30 days with deleted_at set, then the base's purge removes it (AddBinPurge("item")). Every read of items says deleted_at is null (Visible.Item). Adds only.
alter table item add column deleted_at timestamptz;
create index item_bin on item (deleted_at) where deleted_at is not null;

-- an item in the bin leaves the Google link like an item that was moved out of it (its task goes); taken out of the bin it is eligible again and its task is made anew
create or replace function google_item_changed() returns trigger language plpgsql as $$
declare
  eligible uuid;
  link record;
  had_link boolean;
begin
  if current_setting('todo.sync', true) = 'on' then
    if tg_op = 'DELETE' then return old; end if;
    return new;
  end if;

  if tg_op = 'DELETE' then
    for link in select user_id, list_id, google_id from google_link where item_id = old.id and closed_at is null loop
      -- a person who is being deleted keeps their Google tasks (the token is revoked, nothing more is written)
      if exists (select 1 from users where id = link.user_id) then
        insert into google_outbox (user_id, op, list_id, google_id) values (link.user_id, 'delete', link.list_id, link.google_id) on conflict do nothing;
      end if;
    end loop;
    delete from google_outbox where item_id = old.id and op = 'upsert';
    update google_sync set next_sync_at = least(next_sync_at, now() + interval '1 minute') where user_id = old.owner_id;
    return old;
  end if;

  -- only a private, open item of a person in an area that person linked to a Google list goes to Google
  select gl.id into eligible from google_list gl
   where new.owner_id is not null and new.area_id is not null and new.state <> 'dropped' and new.deleted_at is null
     and gl.area_id = new.area_id and gl.user_id = new.owner_id and gl.chosen and gl.state <> 'gone';

  select user_id, list_id, google_id into link from google_link where item_id = new.id and closed_at is null;
  had_link := found;
  if had_link and (eligible is null or eligible <> link.list_id) then
    -- it left the link (made the household's, moved out of the area, another linked area): its task goes, the link ends
    insert into google_outbox (user_id, op, list_id, google_id) values (link.user_id, 'delete', link.list_id, link.google_id) on conflict do nothing;
    delete from google_link where item_id = new.id;
    delete from google_outbox where item_id = new.id and op = 'upsert';
  end if;
  if eligible is not null then
    insert into google_outbox (user_id, item_id, op) values (new.owner_id, new.id, 'upsert')
    on conflict (item_id) where op = 'upsert' do update set next_at = now(), attempts = 0, failed = false, last_error = null;
  end if;
  -- a queued look pulls the person's next run forward to a minute
  if eligible is not null or had_link then
    update google_sync set next_sync_at = least(next_sync_at, now() + interval '1 minute') where user_id = new.owner_id;
  end if;
  return new;
end $$;
