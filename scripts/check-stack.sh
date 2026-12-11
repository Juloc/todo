#!/usr/bin/env bash
# Checks the production stack file (deploy/stack/docker-compose.yml) by the rules base's check-app.sh applies to the app's own Compose file (OPS-01, OPS-02),
# plus what only a production file needs: no published port at all (the app sits on Caddy's external network "proxy", the database never does),
# and an image tag equal to <Version> in Directory.Build.props, or a dev tag (dev-<sha> of a dev image, <Version>-dev.N of a dev release); anything else is refused.
# Usage: scripts/check-stack.sh            (CI runs it on every push; release.yml runs it before an image is built)
set -euo pipefail
cd "$(dirname "$0")/.."
f=deploy/stack/docker-compose.yml
fail=0
bad() { echo "$1: $2" >&2; fail=1; }
# the lines of one service (from "  name:" to the next service or the next top-level key), and of one top-level key
service() { awk -v s="  $1:" '$0 == s { on = 1; next } on && (/^  [a-z0-9_-]+:$/ || /^[a-z]/) { on = 0 } on' "$f"; }
top() { awk -v s="$1:" '$0 == s { on = 1; next } on && /^[a-z]/ { on = 0 } on' "$f"; }

[ -f "$f" ] || { echo "OPS-01: $f is missing" >&2; exit 1; }
! grep -nE '\$\{|\$[A-Za-z_]|env_file' "$f" >/dev/null || bad OPS-02 "the stack file uses variables or an env file"
! grep -nE '^\s+(security_opt|cap_drop|cap_add|read_only|tmpfs|healthcheck|user|entrypoint|command):' "$f" >/dev/null \
  || bad OPS-02 "the stack file is not minimal: user, rights, health check and start command belong in the image"
[ "$(top volumes | grep -cE '^  [a-z0-9_-]+:$')" -le 2 ] || bad OPS-01 "the stack file has more than two volumes (data and db)"
! grep -qE '^\s+ports:' "$f" || bad OPS-01 "a service publishes a port: todo is reached through Caddy's network only"
service app | grep -qE '^\s+- proxy$' || bad OPS-01 "the app is not on Caddy's network proxy"
service app | grep -qE '^\s+- default$' || bad OPS-01 "the app is not on the stack's own network (default), where the database is"
! service db | grep -qE 'proxy' || bad OPS-01 "the database is on Caddy's network: never"
top networks | grep -A1 -E '^  proxy:$' | grep -qE '^\s+external: true$' || bad OPS-01 "the network proxy is not declared as external"
! grep -qE '^\s+(- )?(subnet|ipv4_address|ipv6_address|ip_range|gateway):' "$f" || bad SEC-06 "an address or subnet stands in the stack file: it belongs in the stack repository only"
! grep -qE '^\s+(BASE_DB|TZ):' "$f" || bad OPS-02 "a new stack needs no BASE_DB and no TZ (base 0.4.12)"

version="$(sed -n 's|.*<Version>\(.*\)</Version>.*|\1|p' Directory.Build.props | head -1)"
tag="$(sed -n 's|^\s*image: ghcr.io/juloc/todo:\(.*\)$|\1|p' "$f")"
dev_sha='^dev-[0-9a-f]{7,40}$'
dev_n="^${version//./\\.}-dev\\.[0-9]+$"
if [ "$tag" != "$version" ] && ! [[ "$tag" =~ $dev_sha ]] && ! [[ "$tag" =~ $dev_n ]]; then
  bad OPS-05 "the stack pins todo:$tag, which is neither $version (Directory.Build.props), nor dev-<sha>, nor $version-dev.N"
fi

[ "$fail" = 0 ] && echo "stack file ok (todo:$tag)"
exit "$fail"
