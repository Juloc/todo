-- Repeats of Google's own (docs/GOOGLE-SYNC.md): Google's interface does not say that a task repeats, so the tasks that came from it are remembered by title, and a series is asked about once. Adds only.
create table google_series_task (
  id        bigserial primary key,
  list_id   uuid not null references google_list (id) on delete cascade,
  google_id text not null,
  item_id   uuid references item (id) on delete set null,
  title_key text not null
);
create index google_series_task_key on google_series_task (list_id, title_key);
create index google_series_task_google on google_series_task (list_id, google_id);
create index google_series_task_item on google_series_task (item_id);

create table google_series (
  user_id     uuid not null references users (id) on delete cascade,
  list_id     uuid not null references google_list (id) on delete cascade,
  title_key   text not null,
  title       text not null,
  answer      text check (answer in ('yes', 'no')),          -- null: asked, not answered
  answered_at timestamptz,
  item_id     uuid references item (id) on delete set null,  -- yes: the one repeating item
  n           smallint not null,
  unit        text not null check (unit in ('day', 'week', 'month')),
  next_due    date not null,                                  -- the day of the occurrence at Google (or the one expected)
  undo        jsonb,                                          -- yes: what was before
  primary key (list_id, title_key)
);
create index google_series_item on google_series (item_id);

insert into google_series_task (list_id, google_id, item_id, title_key)
select l.list_id, l.google_id, l.item_id, upper(regexp_replace(btrim(i.title), '\s+', ' ', 'g')) from google_link l join item i on i.id = l.item_id;
