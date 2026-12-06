#!/usr/bin/env bash
# Runs the tests and prints which lines of dnlib they execute, per source directory.
#
# usage: tests/coverage.sh [--slow] [--html] [--roslyn] [--minimum <percent>] [leg...]
#
# --minimum fails (exit code 1) if less than that percentage of dnlib's lines is covered, so a change that
# removes tests or adds a lot of untested code is noticed.
#
# --html also writes an HTML report that shows dnlib's source code with the covered and the uncovered lines:
# open tests/coverage/html/index.html in a browser. It's written by coverage-html.py, which can also merge
# the reports of several runs (eg. the ones of the Windows and Ubuntu CI jobs).
#
# --roslyn is --html with semantic highlighting: types, methods, fields etc. have their own colors. It's slower,
# the code is compiled with Roslyn (the tool in coverage-highlighter).
#
# The arguments are those of tests/test.sh. The default is the net10.0 leg only; with several legs, a line is
# covered if any leg covers it. The reports are written to tests/coverage/ (Cobertura XML, one per leg).
#
# The "mono" leg runs the tests of test-mono-resolver.sh (AssemblyResolver's code that only runs on Mono) with
# Mono's coverage profiler: dotnet-coverage can't measure Mono. coverage-mono.py converts its report after all
# legs have run: it only has the lines that the reports of the other legs have (eg. not the code in #if blocks
# of dnlib's net45 build), so it can only make lines covered, not add lines.
#
# Needs dotnet-coverage, a local tool (its version is in .config/dotnet-tools.json): dotnet tool restore
set -euo pipefail

cd "$(dirname "$0")"
if ! dotnet tool run dotnet-coverage --version >/dev/null 2>&1; then
	echo "dotnet-coverage wasn't found. Install it with: dotnet tool restore" >&2
	exit 1
fi

options=()
legs=()
summary_options=()
html=0
html_options=()
while [ $# -gt 0 ]; do
	if [ "$1" = "--slow" ]; then
		options+=("$1")
	elif [ "$1" = "--html" ]; then
		html=1
	elif [ "$1" = "--roslyn" ]; then
		html=1
		html_options+=("$1")
	elif [ "$1" = "--minimum" ]; then
		summary_options+=(--minimum "$2")
		shift
	else
		legs+=("$1")
	fi
	shift
done
if [ ${#legs[@]} -eq 0 ]; then
	legs=(net10.0)
fi

# The full path of this bash: on Windows, dotnet-coverage would start the "bash" of the Windows Subsystem for
# Linux (C:\Windows\System32\bash.exe) and not Git Bash
bash_path=$BASH
if command -v cygpath >/dev/null; then
	bash_path=$(cygpath -m "$BASH")
fi

# On Windows (Git Bash), Python needs the Windows form of the path (pwd -W), and python3 can be missing
source_directory=$(cd ../src && (pwd -W 2>/dev/null || pwd))
python=python3
if ! command -v python3 >/dev/null; then
	python=python
fi

rm -rf coverage
mkdir coverage
for leg in "${legs[@]}"; do
	if [ "$leg" = mono ]; then
		# Mono writes the coverage when the process exits, but Mono 6 often crashes when it exits (after the
		# tests have run, see test.sh), or even before. Then there's no coverage: it's run again. If there's
		# coverage, the tests ran to the end and the result of the tests counts. -O=-aot: Mono can't measure
		# the code of its precompiled (AOT) files. In CI, Mono runs in a container (DNLIB_TEST_MONO, see
		# mono-docker/mono.sh): the coverage profiler of Ubuntu's Mono crashes.
		mono_file=$PWD/coverage/mono.xml
		for attempt in 1 2 3 4 5 6 7 8 9 10; do
			rm -f "$mono_file"
			result=0
			MONO_ENV_OPTIONS="-O=-aot --profile=coverage:output=$mono_file" ./test-mono-resolver.sh || result=$?
			if tail -c 100 "$mono_file" 2>/dev/null | grep -q "</coverage>"; then
				if [ $result -ne 0 ]; then
					echo "The Mono tests failed" >&2
					exit 1
				fi
				break
			fi
			echo "Mono crashed before it wrote the coverage, run $attempt"
		done
		if ! tail -c 100 "$mono_file" 2>/dev/null | grep -q "</coverage>"; then
			echo "Mono didn't write the coverage" >&2
			exit 1
		fi
		continue
	fi
	# The test process is started by test.sh, dotnet-coverage also collects from child processes
	dotnet tool run dotnet-coverage collect --output-format cobertura --output "coverage/$leg.cobertura.xml" \
		"$bash_path" ./test.sh ${options[@]+"${options[@]}"} "$leg"
done
if [ -f coverage/mono.xml ]; then
	other_reports=(coverage/*.cobertura.xml)
	if [ -f "${other_reports[0]}" ]; then
		$python coverage-mono.py "${other_reports[@]/#/--lines-of=}" coverage/mono.xml coverage/mono.cobertura.xml
	else
		$python coverage-mono.py coverage/mono.xml coverage/mono.cobertura.xml
	fi
	rm coverage/mono.xml
fi

# The HTML report is written first: it's also wanted when the coverage is below the minimum
if [ $html = 1 ]; then
	$python coverage-html.py ${html_options[@]+"${html_options[@]}"} --output coverage/html "$source_directory" coverage/*.cobertura.xml
fi

$python coverage-summary.py ${summary_options[@]+"${summary_options[@]}"} "$source_directory" coverage/*.cobertura.xml | tee coverage/summary.txt
