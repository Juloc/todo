-- The return addresses (redirect_uris) the uploaded Google client file lists. They are public values (not secret); the Google page compares them with Todo's own callback address and says yes or no.
alter table google_client add column redirect_uris text[] not null default '{}';
