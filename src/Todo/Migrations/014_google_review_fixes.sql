-- Google review fixes (12/13 Dec review: google-1, google-4, google-9). Adds only.

-- google-1: what each side last agreed for the two texts that Todo cuts on read. A push sends a text only when Todo's differs from this; null means "not known" (a link made before this
-- migration): both texts are sent as before.
alter table google_link add column title_hash text, add column note_hash text;

-- google-4: the pairs of an unlinked list. An unlink keeps who is paired with whom (no text, no token), so linking the same list to the same area again takes the pairs up and the first
-- pull decides each pair by its fingerprint instead of making a second item and a second task for everything. Keyed by Google's own list id, so it does not depend on the list row.
create table google_unlinked (
  item_id          uuid primary key references item (id) on delete cascade,
  user_id          uuid not null references users (id) on delete cascade,
  list_google_id   text not null,
  google_id        text not null,
  parent_google_id text,
  synced_hash      text not null,
  title_hash       text,
  note_hash        text,
  google_updated   timestamptz,
  closed_at        timestamptz
);
create index google_unlinked_list on google_unlinked (user_id, list_google_id);

-- google-9: a task of a list that could not be taken over (the limit of linked items): it is told once in the log; the row goes when the task is taken over or deleted, or the list is unlinked
create table google_skipped (
  list_id   uuid not null references google_list (id) on delete cascade,
  google_id text not null,
  reason    text not null,
  primary key (list_id, google_id)
);

-- google-1: links made before the hashes existed have none; the first run reads every task again so the pull can fill them (from a task whose fields are what both agreed) before a push
update google_list set cursor = null where chosen;
