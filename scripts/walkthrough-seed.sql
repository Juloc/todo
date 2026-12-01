-- Rows for the walkthrough (base/tools/walkthrough.sh) and the README pictures (dev/screenshots.sh): run once in its throwaway database, after the test account exists.
-- Made-up data only (SEC-06, scope rule 7): a household of two adults (the test account and "ines"), household areas and one private one, chores with a year of
-- history done by both, one-off tasks, one item late, one title long enough to wrap on a phone. Ids are todo's own block (…0001xx), so a merge never meets another app's.

-- Three more people for the people pages: one active (she does chores too), one blocked, one invited who has no link any more. No password and no key anybody could use.
insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) values
  ('00000000-0000-7000-8000-0000000000a1', 'ines', '', '', true, array['member'], 'active'),
  ('00000000-0000-7000-8000-0000000000a2', 'noor', '', '', true, array['member'], 'blocked'),
  ('00000000-0000-7000-8000-0000000000a3', 'omar', '', '', false, array['member'], 'invited');

insert into area (id, owner_id, name, icon) values
  ('00000000-0000-7000-8000-000000000101', null, 'Bathroom', 'drop'),
  ('00000000-0000-7000-8000-000000000102', null, 'Kitchen', 'coffee'),
  ('00000000-0000-7000-8000-000000000103', null, 'Living room', 'home'),
  ('00000000-0000-7000-8000-000000000104', null, 'Garden', 'sun'),
  ('00000000-0000-7000-8000-000000000105', (select id from users where name <> 'ines' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1), 'Papers', 'folder');

-- the items: chores of the household (one late), a weekday chore, a monthly one, two one-off tasks (one private), a paused chore
insert into item (id, owner_id, area_id, title, note, rule_kind, rule_n, rule_unit, rule_days, starts_on, due_on, minutes) values
  ('00000000-0000-7000-8000-000000000111', null, '00000000-0000-7000-8000-000000000101', 'Clean the bathroom', 'Sink, shower, mirror and the floor.', 'after', 7, 'day', 0, current_date - 400, null, 45),
  ('00000000-0000-7000-8000-000000000112', null, '00000000-0000-7000-8000-000000000103', 'Water the plants', '', 'every', 3, 'day', 0, current_date - 300, null, 10),
  ('00000000-0000-7000-8000-000000000113', null, '00000000-0000-7000-8000-000000000102', 'Take out the bins', '', 'weekdays', 1, 'week', 1 | 8, current_date - 200, null, 5),
  ('00000000-0000-7000-8000-000000000114', null, '00000000-0000-7000-8000-000000000102', 'Descale the kettle', '', 'after', 1, 'month', 0, current_date - 365, null, 15),
  ('00000000-0000-7000-8000-000000000115', null, '00000000-0000-7000-8000-000000000104', 'Mow the lawn', '', 'after', 2, 'week', 0, current_date - 200, null, 60),
  ('00000000-0000-7000-8000-000000000116', null, '00000000-0000-7000-8000-000000000103', 'Change the bed sheets in every room, including the guest room and the children''s rooms', '', 'after', 2, 'week', 0, current_date - 30, null, 40),
  ('00000000-0000-7000-8000-000000000117', (select id from users where name <> 'ines' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1),
       '00000000-0000-7000-8000-000000000105', 'Call the tax office', 'Ask about the form for last year.', null, null, null, null, null, current_date, 20),
  ('00000000-0000-7000-8000-000000000118', null, '00000000-0000-7000-8000-000000000104', 'Order seeds for spring', '', null, null, null, null, null, current_date + 3, null),
  ('00000000-0000-7000-8000-000000000119', null, '00000000-0000-7000-8000-000000000104', 'Clean the gutters', '', 'after', 6, 'month', 0, current_date - 300, null, 90);
update item set paused = true where id = '00000000-0000-7000-8000-000000000119';

-- a year of history: the bathroom every 7 to 9 days (the last one 8 days ago: 1 day late), by turns; the plants every 3 days; the bins twice a week; the kettle monthly; the lawn in summer
insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
select gen_random_uuid(), '00000000-0000-7000-8000-000000000111',
       case when g % 9 in (0, 3, 5, 8) then '00000000-0000-7000-8000-0000000000a1'::uuid else (select id from users where name <> 'ines' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1) end,
       current_date - (8 + g * 8 + (g % 3)), (current_date - (8 + g * 8 + (g % 3))) + time '09:30', (current_date - (8 + g * 8 + (g % 3))) + time '09:30', null, case when g = 0 then 'later' else 'tap' end
from generate_series(0, 44) g;
insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
select gen_random_uuid(), '00000000-0000-7000-8000-000000000112',
       case when g % 2 = 0 then '00000000-0000-7000-8000-0000000000a1'::uuid else (select id from users where name <> 'ines' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1) end,
       current_date - 3 * g, (current_date - 3 * g) + time '07:40', (current_date - 3 * g) + time '07:40', current_date - 3 * g, 'tap'
from generate_series(1, 90) g;
insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
select gen_random_uuid(), '00000000-0000-7000-8000-000000000113', '00000000-0000-7000-8000-0000000000a1', d, d + time '07:10', d + time '07:10', d, 'tap'
from generate_series(current_date - 190, current_date - 1, interval '1 day') d where extract(isodow from d) in (1, 4);
insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
select gen_random_uuid(), '00000000-0000-7000-8000-000000000114', (select id from users where name <> 'ines' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1),
       current_date - 30 * g - 12, (current_date - 30 * g - 12) + time '18:00', (current_date - 30 * g - 12) + time '18:00', null, 'tap'
from generate_series(0, 11) g;
insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
select gen_random_uuid(), '00000000-0000-7000-8000-000000000115', '00000000-0000-7000-8000-0000000000a1',
       current_date - 14 * g - 5, (current_date - 14 * g - 5) + time '16:00', (current_date - 14 * g - 5) + time '16:00', null, 'tap'
from generate_series(0, 12) g;
