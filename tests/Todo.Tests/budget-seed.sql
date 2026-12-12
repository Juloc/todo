-- Rows for the page budget test (PageBudgetTests): run once, before the pages are asked, with the id of the test person as $1. ONE statement (a command with a parameter
-- holds one), its parts chained by data-modifying CTEs. Made-up data only (SEC-06). Every list of the app has 10 000 rows here, so a page that asks in a loop or draws
-- everything is red: 20 areas (half the household's, half the person's own), 10 000 items (chores and one-off tasks, half of them private) and 10 000 completions, and 20 labels (half the household's) on the items.
with areas as (
  insert into area (id, owner_id, name, icon)
  select gen_random_uuid(), case when g % 2 = 0 then null else $1::uuid end, 'Area ' || g, 'home'
  from generate_series(0, 19) g
  returning id, owner_id
), numbered as (
  select id, owner_id, row_number() over (order by id) - 1 as k from areas
), items as (
  insert into item (id, owner_id, area_id, title, note, rule_kind, rule_n, rule_unit, rule_days, starts_on, due_on)
  select gen_random_uuid(), case when g % 2 = 0 then null else $1::uuid end,
         (select n.id from numbered n where n.k = g % 20 and (n.owner_id is null or g % 2 = 1)),
         'Item ' || g || ' & more', 'Note ' || g,
         case when g % 4 = 0 then null when g % 4 = 1 then 'after' when g % 4 = 2 then 'every' else 'weekdays' end,
         case when g % 4 = 0 then null else 1 + g % 14 end,
         case when g % 4 = 0 then null when g % 4 = 3 then 'week' else 'day' end,
         case when g % 4 = 3 then 1 + g % 127 else 0 end,
         case when g % 4 = 0 then null else current_date - (g % 60) end,
         case when g % 4 = 0 then current_date + (g % 30) - 10 else null end
  from generate_series(1, 10000) g
  returning id
), labs as (
  insert into label (id, owner_id, name, colour)
  select gen_random_uuid(), case when g % 2 = 0 then null else $1::uuid end, 'Label ' || g, g % 10
  from generate_series(0, 19) g
  returning id
), tagged as (
  insert into item_label (item_id, label_id)
  select i.id, (select l.id from (select id, row_number() over (order by id) - 1 as k from labs) l where l.k = i.n % 20)
  from (select id, row_number() over () as n from items) i
  returning item_id
), inbox as (
  insert into item (id, owner_id, title)      -- no day, no area, no rule: the Eingang (60, so its 50-row cap shows)
  select gen_random_uuid(), case when g % 2 = 0 then null else $1::uuid end, 'Inbox ' || g
  from generate_series(1, 60) g
  returning id
)
insert into completion (id, item_id, done_by, done_on, done_at, source)
select gen_random_uuid(), i.id, $1::uuid, current_date - (n % 400)::int, now() - ((n % 400)::int * interval '1 day'), 'tap'
from (select id, row_number() over () as n from items) i;
