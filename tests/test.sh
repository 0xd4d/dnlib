#!/usr/bin/env bash
# Builds and runs the tests against one or more builds of dnlib.
#
# usage: tests/test.sh [--slow] [--parallel] [leg...]
#
# --slow also runs the slow tests (trait Category=Slow), eg. the tests that use every assembly of the runtime.
#
# --parallel builds the legs one after the other (they share obj directories) and then runs the tests of two legs
# at a time. The output of a leg is shown when its tests have finished.
#
# Legs (default: the first five):
#   net10.0          dnlib's net10.0 build
#   netstandard2.0   dnlib's netstandard2.0 build, tests run on .NET 10
#   net45            dnlib's net45 build, tests run on .NET Framework 4.8 (Mono if this isn't Windows)
#   net35            dnlib's net35 build, tests run on .NET Framework 4.8 (Mono if this isn't Windows)
#   checked          dnlib's net10.0 build with checked arithmetic (integer overflow throws an OverflowException;
#                    only dnlib is checked, not the tests)
#   tr-TR, sv-SE, th-TH   dnlib's net10.0 build, the tests run with that culture: Turkish has another upper case i
#                    and lower case I, Swedish another negative sign (and a decimal comma), and Thai string
#                    searches that aren't ordinal find other things. Not on Windows (the culture is set with LC_ALL).
#   invariant        dnlib's net10.0 build, the tests run in .NET's globalization-invariant mode (no culture data)
#
# Options after "--" are passed to the test program, eg. tests/test.sh net10.0 -- -class dnlib.Tests.IO.DataReaderPositionTests
#
# If DNLIB_TEST_MONO is set, it's the program that is used instead of the mono command (eg. mono-docker/mono.sh).
set -euo pipefail

cd "$(dirname "$0")"
configuration=Release
project=dnlib.Tests/dnlib.Tests.csproj

legs=()
test_args=()
slow=false
parallel=false
while [ $# -gt 0 ]; do
	if [ "$1" = "--slow" ]; then
		slow=true
		shift
		continue
	fi
	if [ "$1" = "--parallel" ]; then
		parallel=true
		shift
		continue
	fi
	if [ "$1" = "--" ]; then
		shift
		test_args=("$@")
		break
	fi
	legs+=("$1")
	shift
done
if ! $slow; then
	test_args=(-trait- "Category=Slow" ${test_args[@]+"${test_args[@]}"})
fi
if [ ${#legs[@]} -eq 0 ]; then
	legs=(net10.0 netstandard2.0 net45 net35 checked)
fi

mono=${DNLIB_TEST_MONO:-mono}

is_windows=false
case "$(uname -s)" in
	MINGW*|MSYS*|CYGWIN*) is_windows=true ;;
esac

# get_leg_settings <leg>
# Sets the variables of the caller, which declares them as local:
#   tfm         target framework of the test program
#   out         output directory of the test program. It's set in Directory.Build.props: every variant of dnlib has
#               its own.
#   build_args  MSBuild properties
#   test_env    environment variables of the test program (.NET only)
get_leg_settings() {
	local leg=$1 bin=dnlib.Tests/bin/$configuration
	tfm=net10.0
	out=$bin/net10.0
	build_args=()
	test_env=()
	case "$leg" in
		net10.0) ;;
		netstandard2.0)
			out=$bin/dnlib-netstandard2.0/net10.0
			build_args=(-p:DnlibTfm=netstandard2.0)
			;;
		net45)
			tfm=net48
			out=$bin/net48
			;;
		net35)
			tfm=net48
			out=$bin/dnlib-net35/net48
			build_args=(-p:DnlibTfm=net35)
			;;
		checked)
			out=$bin/dnlib-checked/net10.0
			build_args=(-p:DnlibChecked=true)
			# No inlining: the tests find out whether an overflow happened in dnlib by looking at the method that
			# threw it (CheckedArithmeticWatcher), and a small dnlib method that the JIT inlined into a test or into
			# the runtime's code isn't that method. It makes the tests about 20% slower. Only the test program needs
			# the variable.
			test_env=(DOTNET_JitNoInline=1)
			;;
		tr-TR|sv-SE|th-TH)
			if $is_windows; then
				echo "The $leg leg needs LC_ALL, which .NET doesn't read on Windows" >&2
				exit 1
			fi
			# DNLIB_TEST_CULTURE: a test checks that the tests really run with the culture (TestCultureTests)
			test_env=("LC_ALL=${leg/-/_}.UTF-8" "DNLIB_TEST_CULTURE=$leg")
			;;
		invariant)
			# Some tests create cultures (eg. 'de'), which invariant mode only allows with the second variable
			test_env=(DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 DOTNET_SYSTEM_GLOBALIZATION_PREDEFINED_CULTURES_ONLY=0 DNLIB_TEST_CULTURE=invariant)
			;;
		*)
			echo "Unknown leg: $leg" >&2
			exit 1
			;;
	esac
}

# No "set -e" in build_leg and test_leg: the caller checks the result

# build_leg <leg>
build_leg() {
	local tfm out build_args test_env
	get_leg_settings "$1"
	echo "=== $1"
	# -warnaserror alone fails the build but the compiler still writes the test assembly, and the next build
	# with no changed file is up to date and passes. With TreatWarningsAsErrors the compiler doesn't write it.
	dotnet build "$project" -v:m -nologo -c "$configuration" -f "$tfm" -warnaserror -p:TreatWarningsAsErrors=true ${build_args[@]+"${build_args[@]}"}
}

# test_leg <leg>
# Runs the tests of a leg that has been built
test_leg() {
	local tfm out build_args test_env
	get_leg_settings "$1"
	if [ "$tfm" = net10.0 ]; then
		env ${test_env[@]+"${test_env[@]}"} dotnet "$out/dnlib.Tests.dll" ${test_args[@]+"${test_args[@]}"}
	elif $is_windows; then
		"$out/dnlib.Tests.exe" ${test_args[@]+"${test_args[@]}"}
	elif command -v "$mono" >/dev/null; then
		# Mono 6.12 can crash when the process exits, after all tests have run and the summary was printed.
		# The exit code is then wrong, so the summary line decides.
		# It also writes mono_crash.*.json files to the current directory, so run it in the output directory
		# (ignored by git) and delete them.
		# Mono's crash report is long, so it's only shown if the tests didn't pass.
		local log=$out/test-output.log
		(cd "$out" && "$mono" dnlib.Tests.exe ${test_args[@]+"${test_args[@]}"} >test-output.log 2>&1 || true)
		rm -f "$out"/mono_crash.*
		if grep -q "Errors: 0, Failed: 0" "$log"; then
			sed '/Errors: 0, Failed: 0/q' "$log"
		else
			cat "$log"
			return 1
		fi
	else
		echo "Skipped: .NET Framework tests need Windows or Mono"
	fi
}

# Every leg is run, also after a leg has failed: a failure in one leg (eg. only on .NET Framework) shouldn't
# hide the failures of the next ones
failed_legs=()
if $parallel; then
	built_legs=()
	for leg in "${legs[@]}"; do
		if build_leg "$leg"; then
			built_legs+=("$leg")
		else
			failed_legs+=("$leg")
		fi
	done

	logs=$(mktemp -d)
	trap 'rm -rf "$logs"' EXIT
	# Background jobs ignore Ctrl+C
	trap 'trap - TERM; kill 0' INT
	# Pairs and not "wait -n": macOS has bash 3.2
	for ((i = 0; i < ${#built_legs[@]}; i += 2)); do
		pids=()
		for ((j = i; j < i + 2 && j < ${#built_legs[@]}; j++)); do
			test_leg "${built_legs[j]}" >"$logs/$j" 2>&1 &
			pids+=($!)
		done
		for ((j = i; j < i + ${#pids[@]}; j++)); do
			result=0
			wait "${pids[j - i]}" || result=$?
			echo "=== ${built_legs[j]} tests"
			cat "$logs/$j"
			if [ $result -ne 0 ]; then
				failed_legs+=("${built_legs[j]}")
			fi
		done
	done
else
	for leg in "${legs[@]}"; do
		if ! build_leg "$leg" || ! test_leg "$leg"; then
			failed_legs+=("$leg")
		fi
	done
fi
if [ ${#failed_legs[@]} -ne 0 ]; then
	echo "=== Failed legs: ${failed_legs[*]}" >&2
	exit 1
fi
echo "=== All legs passed: ${legs[*]}"
