-- The return addresses of an uploaded Google client file are kept by the base now (outside_clients.redirect_uris, base migration 034, which runs before this script: the base's sets come first in the Migrator).
-- Copy To-Do's own list into the client where the base has none (null = unknown) and the list holds something (an empty list means "no file", which the base reads as unknown too), then drop To-Do's table; nothing reads it any more.
update outside_clients o set redirect_uris = f.redirect_uris
  from google_client_file f
 where o.provider = 'google' and o.redirect_uris is null and f.id = 1 and cardinality(f.redirect_uris) > 0;
drop table google_client_file;
