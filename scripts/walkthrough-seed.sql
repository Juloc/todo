-- Rows for the walkthrough (base/tools/walkthrough.sh) and the README pictures (dev/screenshots.sh): run once in its throwaway database, after the test account exists.
-- Made-up data only (SEC-06, scope rule 7): a household of two adults (the test account and "sam"), household areas and one private one, chores with a year of
-- history done by both, one-off tasks, one item late, one title long enough to wrap on a phone. Ids are todo's own block (…0001xx), so a merge never meets another app's.

-- Three more people for the people pages: one active (she does chores too), one blocked, one invited who has no link any more. No password and no key anybody could use.
insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) values
  ('00000000-0000-7000-8000-0000000000a1', 'sam', '', '', true, array['member'], 'active'),
  ('00000000-0000-7000-8000-0000000000a2', 'alex', '', '', true, array['member'], 'blocked'),
  ('00000000-0000-7000-8000-0000000000a3', 'robin', '', '', false, array['member'], 'invited'),
  -- the family (milestone 2): one more active adult, so a rotation has three people (the test account, sam and jo)
  ('00000000-0000-7000-8000-0000000000a4', 'jo', '', '', true, array['member'], 'active');

insert into area (id, owner_id, name, icon) values
  ('00000000-0000-7000-8000-000000000101', null, 'Bad', 'drop'),
  ('00000000-0000-7000-8000-000000000102', null, 'Küche', 'coffee'),
  ('00000000-0000-7000-8000-000000000103', null, 'Wohnzimmer', 'home'),
  ('00000000-0000-7000-8000-000000000104', null, 'Garten', 'sun'),
  ('00000000-0000-7000-8000-000000000105', (select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1), 'Papiere', 'folder');

-- the items: chores of the household (one late), a weekday chore, a monthly one, two one-off tasks (one private), a paused chore
insert into item (id, owner_id, area_id, title, note, rule_kind, rule_n, rule_unit, rule_days, starts_on, due_on, minutes) values
  ('00000000-0000-7000-8000-000000000111', null, '00000000-0000-7000-8000-000000000101', 'Bad putzen', 'Waschbecken, Dusche, Spiegel und Boden.', 'after', 7, 'day', 0, current_date - 400, null, 45),
  ('00000000-0000-7000-8000-000000000112', null, '00000000-0000-7000-8000-000000000103', 'Blumen gießen', '', 'every', 3, 'day', 0, current_date - 300, null, 10),
  ('00000000-0000-7000-8000-000000000113', null, '00000000-0000-7000-8000-000000000102', 'Tonnen rausstellen', '', 'weekdays', 1, 'week', 1 | 8, current_date - 200, null, 5),
  ('00000000-0000-7000-8000-000000000114', null, '00000000-0000-7000-8000-000000000102', 'Wasserkocher entkalken', '', 'after', 1, 'month', 0, current_date - 365, null, 15),
  ('00000000-0000-7000-8000-000000000115', null, '00000000-0000-7000-8000-000000000104', 'Rasen mähen', '', 'after', 2, 'week', 0, current_date - 200, null, 60),
  ('00000000-0000-7000-8000-000000000116', null, '00000000-0000-7000-8000-000000000103', 'Betten in allen Zimmern neu beziehen, auch im Gästezimmer und in den Kinderzimmern', '', 'after', 2, 'week', 0, current_date - 30, null, 40),
  ('00000000-0000-7000-8000-000000000117', (select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1),
       '00000000-0000-7000-8000-000000000105', 'Finanzamt anrufen', 'Nach dem Formular für das letzte Jahr fragen.', null, null, null, null, null, current_date, 20),
  ('00000000-0000-7000-8000-000000000118', null, '00000000-0000-7000-8000-000000000104', 'Samen für das Frühjahr bestellen', '', null, null, null, null, null, current_date + 3, null),
  ('00000000-0000-7000-8000-000000000119', null, '00000000-0000-7000-8000-000000000104', 'Dachrinnen reinigen', '', 'after', 6, 'month', 0, current_date - 300, null, 90);
update item set paused = true where id = '00000000-0000-7000-8000-000000000119';

-- a year of history: the bathroom every 7 to 9 days (the last one 8 days ago: 1 day late), by turns; the plants every 3 days; the bins twice a week; the kettle monthly; the lawn in summer
insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
select gen_random_uuid(), '00000000-0000-7000-8000-000000000111',
       case when g % 9 in (0, 3, 5, 8) then '00000000-0000-7000-8000-0000000000a1'::uuid else (select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1) end,
       current_date - (8 + g * 8 + (g % 3)), (current_date - (8 + g * 8 + (g % 3))) + time '09:30', (current_date - (8 + g * 8 + (g % 3))) + time '09:30', null, case when g = 0 then 'later' else 'tap' end
from generate_series(0, 44) g;
insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
select gen_random_uuid(), '00000000-0000-7000-8000-000000000112',
       case when g % 2 = 0 then '00000000-0000-7000-8000-0000000000a1'::uuid else (select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1) end,
       current_date - 3 * g, (current_date - 3 * g) + time '07:40', (current_date - 3 * g) + time '07:40', current_date - 3 * g, 'tap'
from generate_series(1, 90) g;
insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
select gen_random_uuid(), '00000000-0000-7000-8000-000000000113', '00000000-0000-7000-8000-0000000000a1', d, d + time '07:10', d + time '07:10', d, 'tap'
from generate_series(current_date - 190, current_date - 1, interval '1 day') d where extract(isodow from d) in (1, 4);
insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
select gen_random_uuid(), '00000000-0000-7000-8000-000000000114', (select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1),
       current_date - 30 * g - 12, (current_date - 30 * g - 12) + time '18:00', (current_date - 30 * g - 12) + time '18:00', null, 'tap'
from generate_series(0, 11) g;
insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
select gen_random_uuid(), '00000000-0000-7000-8000-000000000115', '00000000-0000-7000-8000-0000000000a1',
       current_date - 14 * g - 5, (current_date - 14 * g - 5) + time '16:00', (current_date - 14 * g - 5) + time '16:00', null, 'tap'
from generate_series(0, 12) g;

-- the family (milestone 2): a private item shared with sam and jo and given to sam; a household task given to sam (folded under "For others" on the test account's Today) and one given to the test
-- account; a chore that takes turns among the three, done by each in a different number of times (the fewest is next); and jo away this week, so the rotation skips jo
insert into item (id, owner_id, area_id, title, note, rule_kind, rule_n, rule_unit, rule_days, starts_on, due_on, minutes, assignee_id) values
  ('00000000-0000-7000-8000-000000000121', (select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1),
       '00000000-0000-7000-8000-000000000105', 'Sommerreise planen', 'Termine, Route und wer was mitbringt.', null, null, null, null, null, current_date + 2, 30, '00000000-0000-7000-8000-0000000000a1'),
  ('00000000-0000-7000-8000-000000000122', null, '00000000-0000-7000-8000-000000000103', 'Treppe saugen', '', 'every', 1, 'week', 0, current_date - 90, null, 20, null),
  ('00000000-0000-7000-8000-000000000123', null, '00000000-0000-7000-8000-000000000102', 'Wasserrechnung bezahlen', '', null, null, null, null, null, current_date, 10, '00000000-0000-7000-8000-0000000000a1'),
  ('00000000-0000-7000-8000-000000000124', null, '00000000-0000-7000-8000-000000000103', 'Autoversicherung erneuern', '', null, null, null, null, null, current_date, 15,
       (select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1));
insert into item_share (item_id, user_id) values
  ('00000000-0000-7000-8000-000000000121', '00000000-0000-7000-8000-0000000000a1'),
  ('00000000-0000-7000-8000-000000000121', '00000000-0000-7000-8000-0000000000a4');
insert into item_rotation (item_id, user_id, sort) values
  ('00000000-0000-7000-8000-000000000122', (select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1), 0),
  ('00000000-0000-7000-8000-000000000122', '00000000-0000-7000-8000-0000000000a1', 1),
  ('00000000-0000-7000-8000-000000000122', '00000000-0000-7000-8000-0000000000a4', 2);
insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
select gen_random_uuid(), '00000000-0000-7000-8000-000000000122',
       case when g % 5 in (0, 1, 2) then (select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1)
            when g % 5 in (3) then '00000000-0000-7000-8000-0000000000a1'::uuid else '00000000-0000-7000-8000-0000000000a4'::uuid end,
       current_date - 7 * g - 8, (current_date - 7 * g - 8) + time '11:00', (current_date - 7 * g - 8) + time '11:00', null, 'tap'
from generate_series(0, 9) g;
insert into person_away (id, user_id, from_on, to_on) values
  ('00000000-0000-7000-8000-0000000000b2', '00000000-0000-7000-8000-0000000000a4', current_date - 1, current_date + 6),
  ('00000000-0000-7000-8000-0000000000b3', '00000000-0000-7000-8000-0000000000a1', current_date + 20, current_date + 27);

-- milestone 3: a household checklist (one line ticked) and a household project (steps in order, the first one done, so Today shows the second)
insert into item (id, owner_id, area_id, title, holds, due_on) values
  ('00000000-0000-7000-8000-000000000131', null, null, 'Packliste Wochenendreise', 'checklist', current_date + 2),
  ('00000000-0000-7000-8000-000000000132', null, '00000000-0000-7000-8000-000000000103', 'Wohnzimmer streichen', 'project', null);
insert into item (id, owner_id, parent_id, title, position, state) values
  ('00000000-0000-7000-8000-000000000133', null, '00000000-0000-7000-8000-000000000131', 'Ladekabel', null, 'done'),
  ('00000000-0000-7000-8000-000000000134', null, '00000000-0000-7000-8000-000000000131', 'Zahnbürsten', null, 'open'),
  ('00000000-0000-7000-8000-000000000135', null, '00000000-0000-7000-8000-000000000131', 'Regenjacken', null, 'open'),
  ('00000000-0000-7000-8000-000000000136', null, '00000000-0000-7000-8000-000000000132', 'Farbe aussuchen', 1, 'done'),
  ('00000000-0000-7000-8000-000000000137', null, '00000000-0000-7000-8000-000000000132', 'Boden und Möbel abdecken', 2, 'open'),
  ('00000000-0000-7000-8000-000000000138', null, '00000000-0000-7000-8000-000000000132', 'Wände streichen', 3, 'open'),
  ('00000000-0000-7000-8000-000000000139', null, '00000000-0000-7000-8000-000000000132', 'Alles zurückräumen', 4, 'open');
insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
select gen_random_uuid(), '00000000-0000-7000-8000-000000000136', (select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1),
       current_date - 2, (current_date - 2) + time '10:00', (current_date - 2) + time '10:00', null, 'tap';

-- milestone 4: a private item with the planning fields (an urgent one that may be split into parts), the switch of the first person turned on
insert into item (id, owner_id, area_id, title, due_on, minutes, min_part_minutes, splittable, not_before, priority) values
  ('00000000-0000-7000-8000-000000000141', (select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1), null,
   'Winterkleidung aussortieren', current_date + 9, 120, 30, true, current_date + 2, 1);
insert into person_plan (user_id) select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1;

-- the file of calendar's export staged by the first person (the administrator of the walkthrough), so the preview of the import is walked with a calendar person in it
insert into calendar_import (id, user_id, body) select '00000000-0000-7000-8000-000000000151', id,
  '{"version":1,"exportedAt":"2026-12-05T08:00:00Z","people":[{"id":"00000000-0000-7000-8000-00000000c001","name":"Sam"}],"areas":[],"tasks":[{"id":"00000000-0000-7000-8000-00000000e001","personId":"00000000-0000-7000-8000-00000000c001","title":"Sort the shed","note":"","minutes":30,"splittable":false,"priority":2,"state":"open","source":"hand","createdAt":"2026-11-01T10:00:00Z","updatedAt":"2026-11-01T10:00:00Z"}]}'
from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1;

-- Eingang and Demnächst (slice C): three open items without a day and without an area (the Eingang, one of them private to the test account), and one task in the next week.
insert into item (id, owner_id, title, created_at)
select v.id::uuid, case when v.mine then u.id else null end, v.title, now() - v.ago * interval '1 hour'
from (values
  ('00000000-0000-7000-8000-000000000161', false, 'Klempner anrufen', 2),
  ('00000000-0000-7000-8000-000000000162', false, 'Geschenkideen für Oma sammeln', 26),
  ('00000000-0000-7000-8000-000000000163', true, 'Urlaub planen', 50)) v(id, mine, title, ago)
cross join lateral (select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1) u;
insert into item (id, owner_id, title, due_on)
values ('00000000-0000-7000-8000-000000000164', null, 'Packliste Wochenendreise', current_date + 2);

-- labels (slice D): two household labels and one private to the test account, set on two items (colours are the base's cat-0 to cat-9)
insert into label (id, owner_id, name, colour) values
  ('00000000-0000-7000-8000-000000000171', null, 'Einkauf', 2),
  ('00000000-0000-7000-8000-000000000172', null, 'Telefon', 0),
  ('00000000-0000-7000-8000-000000000173', (select id from users where name <> 'sam' and id::text not like '00000000-0000-7000-8000-0000000000a%' order by created_at limit 1), 'Warten', 5);
insert into item_label (item_id, label_id) values
  ('00000000-0000-7000-8000-000000000161', '00000000-0000-7000-8000-000000000172'),
  ('00000000-0000-7000-8000-000000000161', '00000000-0000-7000-8000-000000000173'),
  ('00000000-0000-7000-8000-000000000164', '00000000-0000-7000-8000-000000000171'),
  ('00000000-0000-7000-8000-000000000112', '00000000-0000-7000-8000-000000000171'),
  ('00000000-0000-7000-8000-000000000117', '00000000-0000-7000-8000-000000000172'),
  ('00000000-0000-7000-8000-000000000117', '00000000-0000-7000-8000-000000000173');
