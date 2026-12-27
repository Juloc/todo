-- "Aufräumen", the AI's way: what the AI proposed and what the person chose so far, one per person, so nothing is lost by leaving the window, closing the app or a restart.
-- No title is copied: the item, the proposal and the AI's few words of reason. Replaced by the next ask, no longer shown after a week.
create table tidy_draft (
  user_id uuid primary key references users (id) on delete cascade,
  made_at timestamptz not null,
  items   jsonb not null,
  chosen  jsonb
);
