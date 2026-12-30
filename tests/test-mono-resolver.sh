#!/usr/bin/env bash
# Runs the tests of AssemblyResolver's Mono code on Mono (dnlib's net45 build).
#
# usage: tests/test-mono-resolver.sh [test program options...]
#
# On Mono, AssemblyResolver reads MONO_GAC_PREFIX and MONO_PATH in its static constructor, so they're set here,
# before the test process starts. They point to directories in the build output (ignored by git), and the
# tests (MonoAssemblyResolverTests) write their assemblies to them. The values also have empty entries, a
# duplicate prefix, a prefix that only differs in case, a prefix without a GAC and a directory that doesn't exist. GacTests resolves an assembly of
# the GAC of the Mono that runs the tests.
#
# coverage.sh runs this with Mono's coverage profiler (its "mono" leg).
set -euo pipefail

cd "$(dirname "$0")"
if ! command -v "${DNLIB_TEST_MONO:-mono}" >/dev/null; then
	echo "The mono command (or DNLIB_TEST_MONO) wasn't found" >&2
	exit 1
fi

root=$PWD/dnlib.Tests/bin/Release/mono-resolver
rm -rf "$root"
mkdir -p "$root/prefix/lib/mono/gac" "$root/prefix/lib/mono/4.5/Facades" "$root/prefix/lib/mono/2.0-api" \
	"$root/PREFIX/lib/mono/gac" "$root/no-gac" "$root/path"

export DNLIB_TEST_MONO_RESOLVER_DIR=$root
export MONO_GAC_PREFIX="$root/prefix: :$root/no-gac:$root/prefix:$root/PREFIX:"
export MONO_PATH="$root/path::  :$root/missing"
# The tests skip themselves if they don't run on Mono or the variables aren't set, eg. if the variables are lost
# on the way to Mono (mono-docker/mono.sh). -failSkips makes a skipped test fail, so that can't go unnoticed. The
# Windows-only tests of GacTests always skip on Mono, so they're not run. If no test runs at all (eg. a class was
# renamed), test.sh fails: there's no "Failed: 0" in the summary.
./test.sh net45 -- -class dnlib.Tests.Resolving.MonoAssemblyResolverTests -class dnlib.Tests.Resolving.GacTests \
	-trait- Category=WindowsOnly -failSkips "$@"
