# To-Do

To-Do keeps what your household has to do: what is due today, ticked off in one tap, and when and how often each chore was done. It runs on your own server and works on your phone or in any browser.

![Today on a wide screen: the week as a strip with dots for what is due, then the chores and tasks of the day, late ones first and marked](docs/screenshots/today-wide-light.png)

## What it does

- **See your week at a glance.** A strip of seven days shows with dots what is due when; one tap opens a day.
- **Tick it off in one tap.** Late things come first and are marked. Ticked by mistake? Undo it from the line that appears.
- **Chores come back by themselves.** A set time after the last time ("7 days after the bathroom was last cleaned"), a fixed rhythm ("every 3 days"), or fixed weekdays ("Monday and Thursday"). A task happens once, on a day or some time.
- **Know when and how often.** Every chore shows when it was last done, the usual gap, how often in the last 30 days, and the last 12 months as one square per week in the colour of who did it.
- **Nothing is lost.** Every time something is done is kept. A forgotten one is entered afterwards with its day; one taken back by mistake comes back within ten minutes.
- **The household's or just yours.** An item belongs to everyone in the household or is private, and sits in an area such as kitchen, bathroom or garden.
- **Share the work.** Give an item to a person and it stands on their day (the others see it folded under "For others"). A chore can take turns: whoever did it the fewest times, and is not away, is next. Mark someone away for a week and the chores skip them. Each chore shows who did it how often.
- **Keep Google Tasks in step.** Connect your own Google account under Settings, Google Tasks, and link a Google list to one of your private areas: new tasks arrive as items, your items go back as tasks, ticks and deletes follow. Disconnect at any time; nothing is deleted on either side. Setting it up needs your own Google project (an administrator uploads its client file once); a public [privacy page](docs/GOOGLE-SYNC.md#8-the-pages) says what is read and written.
- **Yours alone.** Everyone signs in with a password and an authenticator app. A private item is seen only by its person and the people they share it with, the administrator included. To-Do speaks German and English and follows your light or dark setting.

## On the phone and on a wide screen

| | |
|---|---|
| ![Today on a phone in light mode: the week strip and the rows of the day with their round ticks](docs/screenshots/today-phone-light.png) | ![Today on a phone in dark mode](docs/screenshots/today-phone-dark.png) |
| ![One chore on a phone: how it comes back, last done, the usual gap, the last 30 days and the year as week squares by person](docs/screenshots/item-phone-light.png) | ![A new item on a phone: the short form with title, household or mine, area and how it comes back](docs/screenshots/new-phone-light.png) |

![One chore on a wide screen in dark mode, with its numbers, the year as week squares and its history](docs/screenshots/item-wide-dark.png)

![All items on a wide screen, with filters by kind and by area and when each is due next](docs/screenshots/all-wide-light.png)

## Install

You need Docker with Compose. In the folder of this repository:

```bash
docker compose up -d --build
```

```bash
docker compose logs app
```

Open `http://localhost:8080`. At the first start the setup asks for the setup code from the log, then creates the first account
(password, authenticator app, recovery codes). There is nothing to configure in files: the settings live in the app. Under People you invite the other adults of your household; under Areas you set up kitchen, bathroom and the rest.

For anything but this machine, put a reverse proxy with HTTPS in front and set its address in the app (Settings, Installation, trusted proxies). A ready stack file for a server is described in [docs/DEPLOY.md](docs/DEPLOY.md).

**Update:** get the new version of the repository and run `docker compose up -d --build` again. The database is brought up to date at the start.

**Backup:** everything worth keeping is in two volumes, `db` (the database) and `data` (the server's key file). Back up both.

## More

- Running it on a server with a reverse proxy: [docs/DEPLOY.md](docs/DEPLOY.md)
- What it is meant to become: [docs/SCOPE.md](docs/SCOPE.md)
- How it is built: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- Working on To-Do: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)
- The pictures and how they are made: [docs/screenshots/README.md](docs/screenshots/README.md)
- What changed in each version: [CHANGELOG.md](CHANGELOG.md)
- The rules of the app family: [base/RULES.md](base/RULES.md)

To-Do is free software under the MIT licence ([LICENSE](LICENSE)).
