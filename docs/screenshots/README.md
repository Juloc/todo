# Screenshots

The pictures in the main README. They show the real program on a throwaway stack. Everything on them is made up: the account `anna`, the areas (Kitchen, Bathroom, Laundry, Garden, Pets), the chores ("Clean the bathroom", "Water the plants", …) and their year of history, drawn by a fixed random source. The password of the account is random and thrown away with the stack (SEC-06, scope rule 7).

| File | Shows |
|---|---|
| `today-wide-light.png` | Today (1440 wide, light): overdue, due today and the next 7 days. The hero of the README |
| `today-phone-light.png` | Today on a phone (375x812, light), with the round tick buttons |
| `today-phone-dark.png` | The same in dark |
| `ticked-phone-light.png` | A chore just ticked off, with the message that offers to undo it |
| `new-chore-phone-light.png` | The dialog for a new chore on a phone |
| `chore-wide-light.png` | One chore: due day, rule, the numbers for 30, 90 and 365 days, the usual gap, a year by month, the history |
| `chores-wide-dark.png` | All chores (dark), with the area filter |
| `chore-phone-dark.png` | One chore on a phone in dark (not in the README; for looking at the phone layout) |
| `chore-phone-light.png` | The same in light (not in the README) |
| `settings-phone-light.png` | The settings on a phone, the whole page: appearance, areas, time zone (not in the README) |
| `later-phone-dark.png` | Entering a completion afterwards, on a phone in dark (not in the README) |
| `removal-undone-phone-light.png` | One chore on a phone after a completion was removed and put back with Undo; the test checks the count before, between and after (not in the README) |

The pictured days follow the day of the run: "today" is the day the script runs, and the history lies in the year before it.

## How they are made

```bash
devq nice -n 10 dev/screenshots.sh
```

The script starts a throwaway stack under its own Compose project (`todo-shots`, `docker-compose.yml` plus `dev/screenshots/compose.yml`, which publishes no port, so it runs next to any other stack), reads the setup code from the app's log and runs Playwright in a container in the app's network (`dev/screenshots/`, image `mcr.microsoft.com/playwright`).

1. The spec's `setup` makes the first account through the setup endpoints (the authenticator code is computed from the secret), sets English and the time zone, and enters the areas, the chores and their history through the API.
2. One SQL statement marks that history as ticked off at made-up times. Through the API it is all "entered afterwards"; only the newest entry of the bathroom keeps that mark, so the pictures show both kinds.
3. The `shot` tests take one picture each. A picture is refused when a toast stands (except the one that shows it), an API call or a script failed, or the page is wider than the screen.

ImageMagick then reduces each picture to 256 colours into this folder, and the stack is removed with its volumes.

Needs Docker with Compose 2.24 or newer and ImageMagick (`magick`). `SHOTS_KEEP=1 dev/screenshots.sh` keeps the stack for a look (`docker compose -p todo-shots ...`); `dev/screenshots.sh down` removes it. Traces of a failed run are in `~/.cache/todo-shots/out/results`.

Not shown: German.
