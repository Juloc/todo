#!/usr/bin/env bash
# Checks the production stack file (deploy/stack/docker-compose.yml) by the rules base's check-app.sh applies to the app's own Compose file (OPS-01, OPS-02),
# plus what only a production file needs: exactly one published port (the app's), and an image tag equal to <Version> in Directory.Build.props.
# Usage: scripts/check-stack.sh            (CI runs it on every push; release.yml runs it before an image is built)
set -euo pipefail
cd "$(dirname "$0")/.."
f=deploy/stack/docker-compose.yml
fail=0
bad() { echo "$1: $2" >&2; fail=1; }

[ -f "$f" ] || { echo "OPS-01: $f is missing" >&2; exit 1; }
! grep -nE '\$\{|\$[A-Za-z_]|env_file' "$f" >/dev/null || bad OPS-02 "the stack file uses variables or an env file"
! grep -nE '^\s+(security_opt|cap_drop|cap_add|read_only|tmpfs|healthcheck|user|entrypoint|command):' "$f" >/dev/null \
  || bad OPS-02 "the stack file is not minimal: user, rights, health check and start command belong in the image"
[ "$(grep -cE '^  [a-z0-9_-]+:$' <(sed -n '/^volumes:/,$p' "$f"))" -le 2 ] || bad OPS-01 "the stack file has more than two volumes (data and db)"
! sed -n '/^  db:/,/^  [a-z]/p' "$f" | grep -qE '^\s+ports:' || bad OPS-01 "the database publishes a port: never"
[ "$(grep -cE '^\s+- "?[0-9.:]*[0-9]+:[0-9]+' "$f")" -eq 1 ] || bad OPS-01 "the stack file publishes not exactly one port"
! grep -qE '^\s+(BASE_DB|TZ):' "$f" || bad OPS-02 "a new stack needs no BASE_DB and no TZ (base 0.4.12)"

version="$(sed -n 's|.*<Version>\(.*\)</Version>.*|\1|p' Directory.Build.props | head -1)"
tag="$(sed -n 's|^\s*image: ghcr.io/juloc/todo:\(.*\)$|\1|p' "$f")"
[ "$tag" = "$version" ] || bad OPS-05 "the stack pins todo:$tag, but Directory.Build.props says $version"

[ "$fail" = 0 ] && echo "stack file ok (todo:$version)"
exit "$fail"
