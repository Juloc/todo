-- "Aufräumen": a day of the person's own choice, beside today, Monday and none.
alter table tidy_step drop constraint tidy_step_what_check;
alter table tidy_step add constraint tidy_step_what_check check (what in ('today', 'monday', 'noday', 'day', 'done', 'keep'));
