# Screenshots

The pictures in the main README. They show the real program on a throwaway instance with the made-up household of `scripts/walkthrough-seed.sql`: the test account `walker` (its name is fixed by the base's walkthrough) and a second adult `sam`, the areas (Bathroom, Kitchen, Living room, Garden, and the private Papers), the chores and tasks ("Clean the bathroom", "Water the plants", "Call the tax office", …) and a year of history. Every name and text is invented; the password of the test account is random and thrown away with the instance (SEC-06, scope rule 7).

They are named `<page>-<phone|wide>-<light|dark>.png`: phone is 375 px, wide 1440 px.

| Page | Address | Shows |
|---|---|---|
| `today` | `/` | Today: the week strip with its dots, the rows of the day, late ones first. The hero of the README is `today-wide-light.png` |
| `item` | `/items/…111` | One chore: how it comes back, the three values, the year as week squares with the legend by person, Done today and Done earlier, the history |
| `all` | `/items` | All open items, filters by kind and by area, when each is due next |
| `new` | `/items/new` | The short form of a new item |
| `areas` | `/settings/areas` | The areas of the household and one's own, and the form for a new one |

## How they are made

```bash
devq nice -n 10 dev/screenshots.sh
```

The script runs the base's walkthrough (`base/tools/walkthrough.sh --pictures`): a throwaway instance with a throwaway PostgreSQL, a test account, the rows of `scripts/walkthrough-seed.sql`, and every page of `PAGES` in the script at 375 px and 1440 px, light and dark, in English, into this folder. It also reports what the walkthrough measures (a page wider than its window, a jump while loading, errors). It needs Docker and a Chromium on the machine; everything is removed afterwards. Then ImageMagick (`magick`) reduces each picture to 256 colours, so twenty pictures stay small in the repository. Look at the pictures before they go in.

The days in the pictures follow the day of the run: "today" is the day the script runs, and the history lies in the year before it.
