#!/usr/bin/env bash
# The pictures of the README (DOC-04, DOC-05), made again from nothing by the base's walkthrough (base/tools/walkthrough.sh --pictures):
#   a throwaway instance with a throwaway PostgreSQL, a test account with a random password nobody keeps, the made-up rows of
#   scripts/walkthrough-seed.sql, and every page of PAGES at 375 px and 1440 px, light and dark, in English, into docs/screenshots/.
#   Chromium is driven with .NET alone (no package); it needs Docker and a Chromium on the machine. Everything is removed afterwards.
#   It also reports what the walkthrough measures (a page wider than its window, a jump while loading, errors).
#
# Usage: dev/screenshots.sh            SHOTS_PAGES="name=path ..." overrides PAGES; SHOTS_OUT another folder than docs/screenshots
#
# What an app changes: PAGES (a name and an address of the app for each picture) and its made-up rows in scripts/walkthrough-seed.sql.
# Pictures are named <name>-<phone|wide>-<light|dark>.png; the README links the ones it shows, each with an alt text (DOC-04).
# Made from the base (templates/app/screenshots.sh). Every name and text in the pictures must be invented (SEC-06): look at them.
set -euo pipefail
root="$(git rev-parse --show-toplevel 2>/dev/null || (cd "$(dirname "$0")/.." && pwd))"
cd "$root"

# ---- the pages: "name=address" (a path of the app) ----
PAGES="${SHOTS_PAGES:-today=/ item=/items/00000000-0000-7000-8000-000000000111 all=/items new=/items/new areas=/settings/areas}"

walk="base/tools/walkthrough.sh"
[ -x "$walk" ] || walk="tools/walkthrough.sh"          # in the base repository itself
[ -x "$walk" ] || { echo "screenshots: no walkthrough found (base/tools/walkthrough.sh; sync the base)" >&2; exit 2; }
out="${SHOTS_OUT:-docs/screenshots}"
"$walk" --pictures "$out" "$PAGES" || exit $?
# smaller for the repository: 256 colours, no metadata (todo's addition; the pictures are about a fifth of their size afterwards)
if command -v magick >/dev/null; then
  for f in "$out"/*.png; do magick "$f" -strip -dither None -colors 256 "PNG8:$f"; done
else
  echo "screenshots: ImageMagick (magick) is missing, the pictures stay large" >&2
fi
