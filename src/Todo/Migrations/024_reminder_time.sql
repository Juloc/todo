-- A task with a time of day reminds at that time (kind 'time'), beside the one message of the morning. "minute" is the minute of the day it was sent for, so a task that is moved to a later time on the same day
-- reminds once more; the other kinds keep -1. An older version goes on working: the column has a default and its inserts name no conflict target.
alter table reminder_sent add column minute smallint not null default -1;
alter table reminder_sent drop constraint reminder_sent_kind_check;
alter table reminder_sent add constraint reminder_sent_kind_check check (kind in ('due', 'turn', 'time'));
alter table reminder_sent drop constraint reminder_sent_pkey;
alter table reminder_sent add primary key (user_id, item_id, kind, occurrence, minute);
