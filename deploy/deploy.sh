#!/bin/sh
# Forced command for the CI deploy key (see README, "Deploy"). The only input it accepts is a
# commit SHA, so a leaked key can do nothing but redeploy an image that already exists in GHCR.
set -eu

sha="${SSH_ORIGINAL_COMMAND:-}"
if ! printf '%s' "$sha" | grep -Eqx '[0-9a-f]{40}'; then
  echo "expected a 40-character commit sha" >&2
  exit 64
fi

cd /opt/ghost
previous=$(sed -n 's/^GHOST_TAG=//p' .env 2>/dev/null || true)

printf 'GHOST_TAG=%s\n' "$sha" > .env
if docker compose pull --quiet && docker compose up -d --wait --wait-timeout 60; then
  docker image prune -af --filter "label=org.opencontainers.image.title=ghost" > /dev/null
  echo "deployed $sha"
  exit 0
fi

echo "deploy of $sha failed" >&2
if [ -n "$previous" ]; then
  printf 'GHOST_TAG=%s\n' "$previous" > .env
  docker compose up -d --wait --wait-timeout 60 && echo "rolled back to $previous" >&2
fi
exit 1
