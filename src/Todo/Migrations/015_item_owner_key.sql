-- The bin on an owner key (base decision 585): item.owner_key is owner_id for a private item and the ONE fixed household key for a household item (owner_id null).
-- The household key is the constant 00000000-0000-0000-0000-000000000001 (Todo.Logic.BinKeys.Household); no person has that id (ids are random or v7).
-- A trigger keeps the column in step on every insert and every change of owner_id ("Für wen?"), so no write path can forget it. Adds only.
alter table item add column owner_key uuid;
update item set owner_key = coalesce(owner_id, '00000000-0000-0000-0000-000000000001'::uuid);
alter table item alter column owner_key set not null;

create function item_owner_key() returns trigger language plpgsql as $$
begin
  new.owner_key := coalesce(new.owner_id, '00000000-0000-0000-0000-000000000001'::uuid);
  return new;
end $$;

create trigger item_owner_key before insert or update of owner_id on item for each row execute function item_owner_key();
create index item_owner_key_idx on item (owner_key);
