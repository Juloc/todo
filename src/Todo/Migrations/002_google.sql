-- Google Tasks sync (docs/GOOGLE-SYNC.md). Tokens and the client secret are stored as Base64 of the base's SecretBox (AES-256-GCM, the row's owner id bound in).

-- the installation's OAuth client (an administrator enters it; the secret is encrypted)
create table google_client (
  id                smallint primary key check (id = 1),
  client_id         text not null,
  client_secret_enc text not null,
  updated_at        timestamptz not null default now()
);

-- the connection of a person: one Google account per person
create table google_connection (
  user_id           uuid primary key references users (id) on delete cascade,
  account_label     text,                                  -- the id of the account's default task list; one person per account
  refresh_token_enc text,
  access_token_enc  text,
  access_expires_at timestamptz,
  scopes            text not null default '',
  status            text not null default 'connected' check (status in ('connected', 'needs_reconnect')),
  status_reason     text,
  connected_at      timestamptz,
  last_ok_at        timestamptz,
  next_sync_at      timestamptz not null default now(),
  last_sync_at      timestamptz,
  fail_streak       int not null default 0,                -- doubles the wait after an error (back-off)
  last_error        text                                   -- a fixed class, never Google's text
);
create unique index google_connection_account on google_connection (lower(account_label)) where account_label is not null;

-- a sign-in under way: the state (hash only), the PKCE verifier and the code wait here, encrypted; used once, ten minutes
create table google_oauth_flow (
  state_hash   text primary key,
  user_id      uuid not null references users (id) on delete cascade,
  session_hash text not null,                              -- the session that began it; only that session may finish it
  verifier_enc text not null,
  redirect_uri text not null,
  code_enc     text,
  created_at   timestamptz not null default now()
);

-- the token of a person who is deleted: copied by a trigger (no foreign key), revoked by the worker
create table google_revoke_queue (
  id         bigserial primary key,
  user_id    uuid not null,
  token_enc  text not null,
  attempts   int not null default 0,
  next_at    timestamptz not null default now(),                -- a failed revoke is tried again later (back-off), until Google answers
  created_at timestamptz not null default now()
);

-- one Google list, linked to one private area of the person (a Google list belongs to one person)
create table google_list (
  id        uuid primary key,
  user_id   uuid not null references users (id) on delete cascade,
  google_id text not null check (length(google_id) between 1 and 300),
  title     text not null,
  area_id   uuid references area (id) on delete set null,
  chosen    boolean not null default false,
  cursor    timestamptz,                                   -- the newest `updated` seen: the next pull asks updatedMin = cursor
  synced_at timestamptz,
  -- a big list is read over several runs: the page token to go on with, the updatedMin of that scan and the newest `updated` seen so far; the cursor moves only when the scan is complete
  resume_token  text,
  resume_min    timestamptz,
  resume_newest timestamptz,
  skip_runs int not null default 0,                        -- consecutive runs that could not read a task: the cursor waits (bounded) so it is tried again
  state     text not null default 'ok' check (state in ('ok', 'catching_up', 'gone'))
);
create unique index google_list_google on google_list (google_id);
create unique index google_list_area on google_list (area_id) where chosen and area_id is not null;
create index google_list_user on google_list (user_id);

-- item <-> task. synced_hash is the fingerprint of the fields (title, note, due, done) as both sides last agreed: the only measure of "who changed"
create table google_link (
  item_id          uuid primary key references item (id) on delete cascade,
  user_id          uuid not null references users (id) on delete cascade,
  list_id          uuid not null references google_list (id) on delete cascade,
  google_id        text not null,
  parent_google_id text,
  synced_hash      text not null,
  google_updated   timestamptz,
  closed_at        timestamptz,                            -- a hidden (cleared) task: nothing is written any more
  created_at       timestamptz not null default now()
);
create unique index google_link_task on google_link (list_id, google_id);

-- what must be looked at: one upsert row per item (no values, the worker reads the item when it works the row) and delete rows that outlive their item
create table google_outbox (
  id         bigserial primary key,
  user_id    uuid not null,                                -- no foreign key: an item deleted with its person must not fail on it
  item_id    uuid,
  op         text not null check (op in ('upsert', 'delete')),
  list_id    uuid references google_list (id) on delete cascade,
  google_id  text,
  attempts   int not null default 0,
  next_at    timestamptz not null default now(),
  last_error text,
  failed     boolean not null default false,
  created_at timestamptz not null default now(),
  check ((op = 'upsert' and item_id is not null) or (op = 'delete' and list_id is not null and google_id is not null))
);
create unique index google_outbox_item on google_outbox (item_id) where op = 'upsert';
create unique index google_outbox_task on google_outbox (list_id, google_id) where op = 'delete';
create index google_outbox_due on google_outbox (user_id, next_at) where not failed;

-- the newest 200 lines per person: conflicts, removals, errors; never a title or a note
create table google_log (
  id      bigserial primary key,
  user_id uuid not null references users (id) on delete cascade,
  at      timestamptz not null default now(),
  kind    text not null,
  detail  text not null default ''
);
create index google_log_user on google_log (user_id, id desc);

-- an item removed because Google deleted its task: hidden from the lists, history kept, restorable for 30 days (RestoreSyncRemoval)
alter table item add column removed_by_sync_at timestamptz;

-- the completions a sync makes carry the source "google"
alter table completion drop constraint completion_source_check;
alter table completion add constraint completion_source_check check (source in ('tap', 'later', 'calendar', 'google'));
alter table completion_trash drop constraint completion_source_check;
alter table completion_trash add constraint completion_source_check check (source in ('tap', 'later', 'calendar', 'google'));

-- A change of an item queues a look for the worker, in ONE place, whichever service made it. The sync's own writes set todo.sync = on in their
-- transaction and are skipped here: that is the echo suppression (a pulled change never goes back out).
create function google_item_changed() returns trigger language plpgsql as $$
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
    update google_connection set next_sync_at = least(next_sync_at, now() + interval '1 minute') where user_id = old.owner_id and status = 'connected';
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
    update google_connection set next_sync_at = least(next_sync_at, now() + interval '1 minute') where user_id = new.owner_id and status = 'connected';
  end if;
  return new;
end $$;

create trigger google_item_after after insert or update on item for each row execute function google_item_changed();
create trigger google_item_before_delete before delete on item for each row execute function google_item_changed();

-- the token of a person who is deleted goes to the revoke queue (the base's UserStore.DeleteAsync stays untouched); their outbox rows go
create function google_person_deleted() returns trigger language plpgsql as $$
begin
  insert into google_revoke_queue (user_id, token_enc)
  select user_id, refresh_token_enc from google_connection where user_id = old.id and refresh_token_enc is not null;
  delete from google_outbox where user_id = old.id;
  return old;
end $$;
create trigger google_person_before_delete before delete on users for each row execute function google_person_deleted();
