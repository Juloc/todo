# Todo

Todo keeps the chores of your household: what is due today, ticked off in one tap, and when and how often each one was done. It runs on your own server and works on your phone or in any browser.

![Today on a wide screen: overdue chores, what is due today and the next seven days, each with its area and when it was last done](docs/screenshots/today-wide-light.png)

## What it does

- **See what is due today.** One list shows what is overdue, what is due today and what comes in the next seven days.
- **Tick it off in one tap.** The next time is worked out by itself. Tapped by mistake? Undo it from the message that appears.
- **Chores come back the way you want.** A set time after the last time ("7 days after the bathroom was last cleaned"), a fixed rhythm ("every 2 weeks"), or fixed weekdays ("Monday and Thursday").
- **Know when and how often.** Every chore shows when it was last done, how often in the last 30, 90 and 365 days, its usual gap and a year by month.
- **Nothing is lost.** Every time a chore is done is kept. A forgotten one can be entered afterwards with its day, and a wrong one can be removed and, within ten minutes, brought back.
- **Sorted by area.** Kitchen, bathroom, garden: each area has a symbol and a colour, and the list can be filtered by it.
- **Yours alone.** Everyone you invite signs in with a password and an authenticator app and sees only their own chores. Todo speaks German and English and follows your light or dark setting.

## On the phone and on a wide screen

| | |
|---|---|
| ![Today on a phone in light mode: the overdue chores on top, each with a round tick button](docs/screenshots/today-phone-light.png) | ![Today on a phone in dark mode](docs/screenshots/today-phone-dark.png) |
| ![A chore ticked off on a phone, with the message that offers to undo it](docs/screenshots/ticked-phone-light.png) | ![A new chore on a phone: name, area and how it comes back](docs/screenshots/new-chore-phone-light.png) |

![One chore on a wide screen: when it is due, how often it was done in 30, 90 and 365 days, its usual gap, a year by month and its history](docs/screenshots/chore-wide-light.png)

![All chores on a wide screen in dark mode, with area filters, when each is due and how it comes back](docs/screenshots/chores-wide-dark.png)

## Install

You need Docker with Compose. In the folder of this repository:

```bash
docker compose up -d --build
```

```bash
docker compose logs app
```

Open `http://localhost:8080`. At the first start the setup asks for the setup code from the log, then creates the first account
(password, authenticator app, recovery codes). There is nothing to configure in files: the settings live in the app. Under Settings you invite the other people of your household and choose your time zone, which decides when a day begins.

For anything but this machine, put a reverse proxy with HTTPS in front and set its address in the app (Settings, Installation, trusted proxies).

**Update:** get the new version of the repository and run `docker compose up -d --build` again. The database is brought up to date at the start.

**Backup:** everything worth keeping is in two volumes, `db` (the database) and `data` (the server's key file). Back up both.

## More

- How Todo is built: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- What it is meant to become: [docs/SCOPE.md](docs/SCOPE.md)
- Running it on a server with a reverse proxy: [docs/DEPLOY.md](docs/DEPLOY.md)
- Working on Todo: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)
- The pictures and how they are made: [docs/screenshots/README.md](docs/screenshots/README.md)
- What changed in each version: [CHANGELOG.md](CHANGELOG.md)
- The rules of the app family: [base/RULES.md](base/RULES.md)

Todo is free software under the MIT licence ([LICENSE](LICENSE)).
