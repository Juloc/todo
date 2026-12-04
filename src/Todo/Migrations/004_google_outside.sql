-- Google Tasks on the base's outside accounts (base decision 367, docs/GOOGLE-SYNC.md). The connection of a person (the account, the sealed tokens, the state) and the installation's client
-- live in the base's tables outside_accounts and outside_clients now; this script only ADDS what the sync keeps for itself and points the triggers at it. Nothing of the old stopgap is dropped here:
-- the move of the stored client, connections and queued revokes is the start step Todo.Google.GoogleMove (the tokens must be sealed again for the base, which SQL cannot do), and the old
-- tables (google_client, google_connection, google_oauth_flow, google_revoke_queue) are dropped by a later migration, after the move has run on every installation.

-- what the sync keeps per person (the columns that were in google_connection next to the tokens)
create table google_sync (
  user_id      uuid primary key references users (id) on delete cascade,
  next_sync_at timestamptz not null default now(),
  last_sync_at timestamptz,
  last_ok_at   timestamptz,
  fail_streak  int not null default 0,                    -- doubles the wait after an error (back-off)
  last_error   text                                       -- a fixed class, never Google's text
);
insert into google_sync (user_id, next_sync_at, last_sync_at, last_ok_at, fail_streak, last_error)
select user_id, next_sync_at, last_sync_at, last_ok_at, fail_streak, last_error from google_connection
on conflict do nothing;

-- the return addresses the uploaded Google client file lists (public values; the base keeps the client itself)
create table google_client_file (
  id            smallint primary key check (id = 1),
  redirect_uris text[] not null default '{}'
);
insert into google_client_file (id, redirect_uris) select id, redirect_uris from google_client where id = 1
on conflict do nothing;

-- A change of an item queues a look for the worker (as before), and now pulls the person's next run forward in google_sync. Whether the person is still connected is asked when the run is due (the base's state).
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
   where new.owner_id is not null and new.area_id is not null and new.state <> 'dropped'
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

-- a person who is deleted: the token goes to the base's revoke queue by the base's own trigger (outside_person_deleted); Todo's trigger only removes the person's outbox rows (no foreign key)
create or replace function google_person_deleted() returns trigger language plpgsql as $$
begin
  delete from google_outbox where user_id = old.id;
  return old;
end $$;
