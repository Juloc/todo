-- An optional time of day for an item (docs/ARCHITECTURE.md, section 14). Adds only: nothing that was there is changed or dropped.
-- Without a time the item is due "some time on its day"; a chore has the same time on every day it comes back.
alter table item add column due_time time;
