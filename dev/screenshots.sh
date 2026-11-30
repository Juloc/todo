#!/usr/bin/env bash
# The pictures of the README (docs/screenshots/README.md), made again from nothing:
#   a throwaway stack (own Compose project "todo-shots", no published port, so it runs next to anything else),
#   Playwright in a container in the app's network (dev/screenshots/) makes the account, the made-up household and its history,
#   one statement marks that history as ticked off (it was entered through the API, so it says "entered afterwards"),
#   then the pictures are taken, ImageMagick makes them small, they land in docs/screenshots/, and the stack is removed with its volumes.
# Usage: dev/screenshots.sh          keep the stack afterwards: SHOTS_KEEP=1 dev/screenshots.sh          remove it: dev/screenshots.sh down
# Heavy (an image build and a browser): run it through devq on a shared machine.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
cd "$repo"
project="${SHOTS_PROJECT:-todo-shots}"
state="${XDG_CACHE_HOME:-$HOME/.cache}/todo-shots"
dc() { docker compose -p "$project" -f docker-compose.yml -f dev/screenshots/compose.yml "$@"; }
teardown() { [ "${SHOTS_KEEP:-}" = 1 ] || { dc --profile shots down -v --remove-orphans >/dev/null 2>&1 || true; rm -f "$state/out/auth.json"; }; }

if [ "${1:-}" = down ]; then dc --profile shots down -v --remove-orphans; exit; fi
command -v magick >/dev/null || { echo "ImageMagick (magick) is missing: it makes the pictures small." >&2; exit 1; }

mkdir -p "$state"; rm -rf "$state/out"; mkdir -p "$state/out"; : > "$state/stack.log"
quiet() { "$@" >>"$state/stack.log" 2>&1 || { echo "Failed: $* (output: $state/stack.log)" >&2; exit 1; }; }

# a fresh stack: no account yet, so the app writes a setup code to its log
dc --profile shots down -v --remove-orphans >/dev/null 2>&1 || true
trap teardown EXIT
quiet dc up -d --build --quiet-pull
quiet dc --profile shots build shots
code=""
for _ in $(seq 1 90); do
  code=$(dc logs app 2>&1 | sed -n 's/.*enter this setup code: \([A-Za-z0-9-]*\).*/\1/p' | tail -1)
  [ -n "$code" ] && break; sleep 1
done
[ -n "$code" ] || { echo "No setup code in the log: the app did not come up (docker compose -p $project logs app)." >&2; exit 2; }

# rootless Docker: root in the container is this user on the host; otherwise run as this user so the pictures belong to them
user="$(id -u):$(id -g)"
if docker info -f '{{.SecurityOptions}}' 2>/dev/null | grep -q rootless; then user=0:0; fi
run() { dc --profile shots run --rm --no-deps -u "$user" -v "$state/out:/out" -e SHOTS_SETUP_CODE="$code" shots "$@" 2>&1 | grep -v '^ Container ' \
  || { echo "The pictures failed (traces and error pictures: $state/out/results)." >&2; exit 1; }; }
# the titles are matched with their file name ("screenshots.spec.mjs"), so the patterns carry their spaces
run -g ' setup$'
# the made-up history happened as taps; only the newest entry of the bathroom stays "entered afterwards", so one such row is in the pictures
quiet dc exec -T db psql -q -U postgres -c "
  update completion k set source = 'tap', done_at = k.done_on + time '08:30' + (random() * interval '10 hours'), entered_at = k.done_on + time '19:00'
  where k.id not in (select k2.id from completion k2 join chore c on c.id = k2.chore_id where c.name = 'Clean the bathroom' order by k2.done_on desc limit 1);"
run -g ' shot '
[ -n "$(ls "$state/out/screenshots/"*.png 2>/dev/null)" ] || { echo "No pictures were made (see above)." >&2; exit 1; }

# smaller: 256 colours, no metadata
mkdir -p docs/screenshots
for f in "$state/out/screenshots/"*.png; do
  magick "$f" -strip -dither None -colors 256 "PNG8:docs/screenshots/$(basename "$f")"
done
ls -l docs/screenshots/*.png
