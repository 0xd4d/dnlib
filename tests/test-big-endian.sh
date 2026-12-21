#!/usr/bin/env bash
# Tests dnlib on a big-endian CPU, in an s390x container (the Dockerfile in tests/big-endian) that Docker runs
# with QEMU's user-mode emulation. It has two parts:
#
# hashes  tests/dnlib.BigEndianTests reads and writes the assemblies of the .NET runtime and its own assemblies
#         (with their portable PDBs), on this machine and in the container, and the output (hashes of everything
#         dnlib read and wrote) must be the same. It's one build of the program and the same files on both
#         machines: the program is built here, and its directory and this machine's .NET runtime directory are
#         mounted in the container. The container's own .NET (built for s390x) only runs the program, its
#         assemblies aren't read. The output has a hash of every file that was read. The program fails if dnlib
#         throws when it reads or writes a file.
#
# tests   The xunit tests (net10.0), first on this machine and then in the container. .NET is another runtime on
#         s390x (the Mono VM, not CoreCLR): the tests that compare dnlib with the runtime, or that give the
#         runtime invalid metadata, skip themselves there (TestRuntime in dnlib.TestUtils). ilasm has no s390x
#         build: the run on this machine saves what ilasm made, and the run in the container uses it
#         (DNLIB_TEST_ILASM_CACHE, see IlAssembler in dnlib.TestUtils). Everything is about 15 times slower in
#         the container, so the tests of the categories Slow and SlowOnEmulatedCpu aren't run there.
#         One test process doesn't use many CPUs there (the Mono VM stops all threads to collect garbage, which
#         is slow when emulated), so the test classes are split over one process per CPU.
#
# usage: tests/test-big-endian.sh [hashes] [tests]     (default: both)
# BIG_ENDIAN_DOCKER_OPTIONS: more options for "docker run", eg. --cpuset-cpus=0-3 to see how long it takes on a
# machine with 4 CPUs (together with "taskset -c 0-3 tests/test-big-endian.sh").
#
# Needs Docker and QEMU's user-mode emulation of s390x (binfmt_misc; in a GitHub workflow:
# tests/big-endian/install-qemu.sh). QEMU 10.x stops the Mono VM when it computes the remainder of two doubles.
set -euo pipefail

cd "$(dirname "$0")"
repo=$(cd .. && pwd)

parts=("$@")
[ ${#parts[@]} -eq 0 ] && parts=(hashes tests)
for part in "${parts[@]}"; do
	case "$part" in
		hashes|tests) ;;
		*) echo "Unknown part: $part (hashes, tests)" >&2; exit 2 ;;
	esac
done

docker build --platform linux/s390x -t dnlib-s390x big-endian

# Runs a command in the s390x container. The repo is mounted at the same path. It runs as the current user so
# the files it writes aren't owned by root. No core files: QEMU writes one (hundreds of MB) if the runtime stops
# the process. The command isn't process 1 of the container (sh is): the kernel ignores a fatal signal that
# process 1 sends to itself, and the container would never end.
# usage: run_s390x <docker options...> -- <command...>
run_s390x() {
	local options=()
	while [ "$1" != "--" ]; do
		options+=("$1")
		shift
	done
	shift
	docker run --rm --platform linux/s390x --ulimit core=0 -v "$repo:$repo" -w "$PWD" \
		--user "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_HOME=/tmp ${options[@]+"${options[@]}"} \
		${BIG_ENDIAN_DOCKER_OPTIONS:-} dnlib-s390x \
		sh -c '"$@"; exit $?' sh "$@"
}

test_hashes() {
	local project=dnlib.BigEndianTests/dnlib.BigEndianTests.csproj
	local out=$PWD/dnlib.BigEndianTests/bin/Release/net10.0

	dotnet build "$project" -v:m -nologo -c Release -warnaserror -p:TreatWarningsAsErrors=true

	local runtime_dir results
	# The newest .NET 10 runtime of this machine: its assemblies are the files that are read
	runtime_dir=$(dotnet --list-runtimes | sed -n 's/^Microsoft\.NETCore\.App 10\.[^ ]* \[\(.*\)\]$/\1/p' | tail -n 1)
	runtime_dir=$runtime_dir/$(ls "$runtime_dir" | grep '^10\.' | sort -V | tail -n 1)
	echo "=== Files: $runtime_dir and $out"

	results=$out/results
	mkdir -p "$results"
	rm -f "$results"/*.txt
	echo "=== This machine"
	dotnet "$out/dnlib.BigEndianTests.dll" "$runtime_dir" "$out" | LC_ALL=C sort > "$results/little-endian.txt"
	# An emulated CPU is slow: one process per CPU (at most 8), each checks a part of the files
	local processes pids=() i
	processes=$(nproc)
	[ "$processes" -gt 8 ] && processes=8
	echo "=== s390x ($processes processes)"
	for ((i = 0; i < processes; i++)); do
		run_s390x -v "$runtime_dir:$runtime_dir:ro" -- \
			dotnet "$out/dnlib.BigEndianTests.dll" --big-endian "--part=$i/$processes" "$runtime_dir" "$out" > "$results/big-endian-$i.txt" &
		pids+=($!)
	done
	# Wait for all of them, also after one has failed: no container is left running
	local failed=false
	for ((i = 0; i < processes; i++)); do
		wait "${pids[$i]}" || failed=true
	done
	if $failed; then
		echo "=== dnlib.BigEndianTests failed on s390x" >&2
		return 1
	fi
	cat "$results"/big-endian-*.txt | LC_ALL=C sort > "$results/big-endian.txt"

	if ! diff "$results/little-endian.txt" "$results/big-endian.txt" > "$results/diff.txt"; then
		echo "=== The output differs ($(grep -c '^<' "$results/diff.txt") of $(wc -l < "$results/little-endian.txt") files):" >&2
		head -n 40 "$results/diff.txt" >&2
		return 1
	fi
	echo "=== Passed: $(wc -l < "$results/little-endian.txt") files, the same output on both machines"
}

test_tests() {
	local project=dnlib.Tests/dnlib.Tests.csproj
	local out=$PWD/dnlib.Tests/bin/Release/net10.0
	local results=$out/big-endian-results
	local filters=(-trait- "Category=Slow")
	# Used at the same path on both machines
	export DNLIB_TEST_ILASM_CACHE=$out/ilasm-cache

	dotnet build "$project" -v:m -nologo -c Release -f net10.0 -warnaserror -p:TreatWarningsAsErrors=true
	rm -rf "$results" "$DNLIB_TEST_ILASM_CACHE"
	mkdir -p "$results"

	echo "=== Tests on this machine"
	dotnet "$out/dnlib.Tests.dll" "${filters[@]}" -result-xml "$results/this-machine.xml"

	# One process per CPU (at most 8: every process has its own young generation, see below)
	local processes
	processes=$(nproc)
	[ "$processes" -gt 8 ] && processes=8
	local classes
	classes=$(dotnet "$out/dnlib.Tests.dll" -list classes -noColor | grep '^dnlib\.' | sort)

	# Every process should take the same time, so the classes are dealt out by the time they took on this machine
	# (from the XML report, which is one line: a <test> element has the class and the time, and its <trait>
	# elements follow it). The slowest class first, each to the process with the least time so far. A class
	# that isn't in the report counts as 0 seconds. Output: "<process> <class>".
	local assignment
	assignment=$({
		tr '>' '\n' < "$results/this-machine.xml" | awk '
			function attribute(name,    text) {
				if (!match($0, " " name "=\"[^\"]*\""))
					return ""
				text = substr($0, RSTART, RLENGTH)
				sub(/^[^"]*"/, "", text)
				sub(/"$/, "", text)
				return text
			}
			function add() { if (type != "" && !not_run) seconds[type] += time; type = "" }
			/^<test / { add(); type = attribute("type"); time = attribute("time"); not_run = 0 }
			/^<trait name="Category" value="SlowOnEmulatedCpu"/ { not_run = 1 }
			END { add(); for (type in seconds) printf "time %s %.3f\n", type, seconds[type] }'
		echo "$classes" | sed 's/^/class /'
	} | awk -v n="$processes" '
		$1 == "time" { seconds[$2] = $3 }
		$1 == "class" { classes[++count] = $2 }
		END {
			# Sort by time, slowest first (the names are sorted: classes with the same time keep their order)
			for (i = 2; i <= count; i++) {
				class = classes[i]
				for (j = i - 1; j >= 1 && seconds[classes[j]] + 0 < seconds[class] + 0; j--)
					classes[j + 1] = classes[j]
				classes[j + 1] = class
			}
			for (i = 1; i <= count; i++) {
				best = 0
				for (p = 1; p < n; p++)
					if (total[p] < total[best] || (total[p] == total[best] && number[p] < number[best]))
						best = p
				total[best] += seconds[classes[i]]
				number[best]++
				print best, classes[i]
			}
		}')
	echo "=== Tests on s390x: $(echo "$classes" | wc -l) test classes, $processes processes"
	local pids=() i
	for ((i = 0; i < processes; i++)); do
		local class_filters=() class
		while read -r class; do
			class_filters+=(-class "$class")
		done < <(echo "$assignment" | awk -v i="$i" '$1 == i { print $2 }')
		# A bigger young generation: fewer garbage collections, which are what makes the emulated Mono VM slow.
		# The time limit is for a test that hangs.
		run_s390x -e DNLIB_TEST_ILASM_CACHE -e MONO_GC_PARAMS=nursery-size=256m -- \
			timeout -s KILL 3000 dotnet "$out/dnlib.Tests.dll" -noColor "${filters[@]}" -trait- "Category=SlowOnEmulatedCpu" \
			-result-xml "$results/$i.xml" "${class_filters[@]}" > "$results/$i.log" 2>&1 &
		pids+=($!)
	done
	local failed=false
	for ((i = 0; i < processes; i++)); do
		wait "${pids[$i]}" || failed=true
		# The summary line is missing if the runtime stopped the process
		local summary
		summary=$(grep -a 'Total: [0-9]*, Errors: [0-9]*, Failed: [0-9]*' "$results/$i.log" | tail -n 1 || true)
		echo "Process $i: ${summary:-no summary, see below}"
		if ! echo "$summary" | grep -q 'Total: [1-9][0-9]*, Errors: 0, Failed: 0,'; then
			failed=true
			# Not the skipped tests
			grep -a -v -A1 '\[SKIP\]$' "$results/$i.log" | grep -a -v '^--$' | tail -n 200 >&2 || true
		fi
	done
	if $failed; then
		echo "=== The tests failed on s390x (the output of every process: $results)" >&2
		return 1
	fi
	echo "=== Passed: the tests on s390x"
}

# Every part is run, also after a part has failed. A part runs in a subshell that isn't the left side of ||, so that
# "set -e" still stops it at its first error.
failed_parts=()
for part in "${parts[@]}"; do
	set +e
	(set -e; "test_$part")
	result=$?
	set -e
	[ $result -eq 0 ] || failed_parts+=("$part")
done
if [ ${#failed_parts[@]} -ne 0 ]; then
	echo "=== Failed: ${failed_parts[*]}" >&2
	exit 1
fi
