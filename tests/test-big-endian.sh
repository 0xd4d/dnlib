#!/usr/bin/env bash
# Tests dnlib on a big-endian CPU: tests/dnlib.BigEndianTests reads and writes the assemblies of the .NET runtime
# and its own assemblies (with their portable PDBs), on this machine and in an s390x container, and the output
# (hashes of everything dnlib read and wrote) must be the same.
#
# It's one build of the program and the same files on both machines: the program is built here, and its directory
# and this machine's .NET runtime directory are mounted in the container. The container's own .NET (built for
# s390x) only runs the program, its assemblies aren't read. The output has a hash of every file that was read.
# The program fails if dnlib throws when it reads or writes a file.
#
# usage: tests/test-big-endian.sh
#
# Needs Docker and QEMU's user-mode emulation of s390x (binfmt_misc; in a GitHub workflow:
# docker/setup-qemu-action). The container is the Dockerfile in tests/big-endian. The xunit tests aren't run
# there: .NET is another runtime on s390x (Mono), where the tests that compare dnlib with the runtime don't work.
set -euo pipefail

cd "$(dirname "$0")"
repo=$(cd .. && pwd)
project=dnlib.BigEndianTests/dnlib.BigEndianTests.csproj
out=$PWD/dnlib.BigEndianTests/bin/Release/net10.0

docker build --platform linux/s390x -t dnlib-s390x big-endian
dotnet build "$project" -v:m -nologo -c Release -warnaserror -p:TreatWarningsAsErrors=true

# The newest .NET 10 runtime of this machine: its assemblies are the files that are read
runtime_dir=$(dotnet --list-runtimes | sed -n 's/^Microsoft\.NETCore\.App 10\.[^ ]* \[\(.*\)\]$/\1/p' | tail -n 1)
runtime_dir=$runtime_dir/$(ls "$runtime_dir" | grep '^10\.' | sort -V | tail -n 1)
echo "=== Files: $runtime_dir and $out"

results=$out/results
mkdir -p "$results"
echo "=== This machine"
dotnet "$out/dnlib.BigEndianTests.dll" "$runtime_dir" "$out" > "$results/little-endian.txt"
echo "=== s390x"
# The directories are mounted at the same paths. It runs as the current user so the files it writes aren't
# owned by root.
docker run --rm --platform linux/s390x -v "$repo:$repo" -v "$runtime_dir:$runtime_dir:ro" -w "$PWD" \
	--user "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_HOME=/tmp dnlib-s390x \
	dotnet "$out/dnlib.BigEndianTests.dll" --big-endian "$runtime_dir" "$out" > "$results/big-endian.txt"

if ! diff "$results/little-endian.txt" "$results/big-endian.txt" > "$results/diff.txt"; then
	echo "=== The output differs ($(grep -c '^<' "$results/diff.txt") of $(wc -l < "$results/little-endian.txt") files):" >&2
	head -n 40 "$results/diff.txt" >&2
	exit 1
fi
echo "=== Passed: $(wc -l < "$results/little-endian.txt") files, the same output on both machines"
