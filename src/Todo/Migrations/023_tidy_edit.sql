-- "Aufräumen": a tidy may also change title, area and repeat. "was" keeps them as they were (null: not changed), "before_version" the version the act found (one act may raise it more than once), and "keep" is the choice that leaves the day.
alter table tidy_step add column was jsonb;
alter table tidy_step add column before_version int;
alter table tidy_step drop constraint tidy_step_what_check;
alter table tidy_step add constraint tidy_step_what_check check (what in ('today', 'monday', 'noday', 'done', 'keep'));
