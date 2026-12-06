#!/usr/bin/env bash
# Runs the mono command in the container of the Dockerfile in this directory: test.sh uses it instead of mono
# if DNLIB_TEST_MONO is the path of this file. Build the image first:
#   docker build -t dnlib-mono tests/mono-docker
#
# The repository is mounted at the same path, so the paths in the arguments and the environment variables are
# the same in the container. The MONO_* and DNLIB_* environment variables are passed to it. Mono runs as the
# current user, so the files it writes aren't owned by root. It's stopped if it runs longer than 10 minutes:
# Mono can hang when it crashes.
set -euo pipefail

repo=$(cd "$(dirname "$0")/../.." && pwd)
env_args=()
while IFS= read -r name; do
	env_args+=(-e "$name")
done < <(env | grep -oE '^(MONO|DNLIB)_[A-Za-z0-9_]*' || true)

exec docker run --rm -v "$repo:$repo" -w "$PWD" --user "$(id -u):$(id -g)" -e HOME=/tmp \
	${env_args[@]+"${env_args[@]}"} dnlib-mono timeout -k 10 600 mono "$@"
