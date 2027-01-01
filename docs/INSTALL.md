# Running To-Do

At the first start the setup asks for the setup code from the log, then creates the first account (password, authenticator app, recovery codes). There is nothing to configure in files: the settings live in the app. Under People you invite the other adults of your household; under Areas you set up kitchen, bathroom and the rest.

For anything but this machine, put a reverse proxy with HTTPS in front and set its address in the app (Settings, Installation, trusted proxies). A ready stack file for a server is described in [DEPLOY.md](DEPLOY.md).

**Google Tasks:** connect your own Google account under Settings, Google Tasks, and link a Google list to one of your private areas. Setting it up needs your own Google project (an administrator uploads its client file once); the [privacy page](GOOGLE-SYNC.md#8-the-pages) says what is read and written.

**Backup:** everything worth keeping is in two volumes, `db` (the database) and `data` (the server's key file). Back up both.
