-- A "no" to "shall this become a routine?": the title (as Routines.Key makes it) is not asked about again.
create table routine_no (
  user_id uuid not null references users (id) on delete cascade,
  title   text not null,
  at      timestamptz not null default now(),
  primary key (user_id, title)
);
