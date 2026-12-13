-- Google review fixes (12/13 Dec review: google-1, google-4, google-9). Adds only.

-- google-1: what each side last agreed for the two texts that Todo cuts on read. A push sends a text only when Todo's differs from this; null means "not known" (a link made before this
-- migration): both texts are sent as before.
alter table google_link add column title_hash text, add column note_hash text;
