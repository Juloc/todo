-- Milestone 3 (docs/ARCHITECTURE.md, section 3). Adds only: the lines and steps of an item are read by their parent, in order.
create index item_parent on item (parent_id, position);
