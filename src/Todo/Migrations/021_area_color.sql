-- the colour of an area: one of the framework's ten category colours (cat-0 to cat-9); none: shown by its place in the order
alter table area add column color smallint check (color between 0 and 9);
-- a resting area: its tasks stay but stand in no list, number, reminder or proposal
alter table area add column resting boolean not null default false;
