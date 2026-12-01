-- Rows for the walkthrough (tools/walkthrough.sh): run once in its throwaway database, after the test account exists.
-- Made-up data only (SEC-06). Every list and table is walked with rows in it, one title long enough to wrap on a phone, and notes on some.
insert into sk_items (id, user_id, title, note, done, created_at)
select ('00000000-0000-7000-8000-0000000000' || lpad(n::text, 2, '0'))::uuid, u.id,
       (array['Water the plants', 'Call the plumber about the kitchen tap', 'Renew the library card', 'Book the train to the coast',
              'A long title that has to wrap on a phone because it says rather more than a title usually does'])[1 + n % 5],
       case when n % 3 = 0 then 'A note with a few words, so the detail page has something to show.' else '' end,
       n % 4 = 0, now() - make_interval(hours => n * 7)
from generate_series(1, 14) as n, (select id from users order by created_at limit 1) as u;

-- Three more people for the people pages: one active, one blocked, one invited who has no link any more (a link is a secret nobody can write into a file). Made-up names, no password and no key that anybody could use.
insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) values
  ('00000000-0000-7000-8000-0000000000a1', 'ines', '', '', true, array['member'], 'active'),
  ('00000000-0000-7000-8000-0000000000a2', 'noor', '', '', true, array['viewer'], 'blocked'),
  ('00000000-0000-7000-8000-0000000000a3', 'omar', '', '', false, array['member'], 'invited');
