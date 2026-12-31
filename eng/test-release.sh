#!/usr/bin/env bash
# Copyright (c) Ice Tea Group LLC.
# Licensed under the MIT license.
#
# Runs the release tests on the committed source and records the result in release-tests.txt, next to this script. The
# publishing workflows accept only a source whose tests passed on Linux: they compare it with that record and run no
# tests themselves.
#
#   test-release.sh              run the tests, write the record; commit it and merge it with the pull request
#   test-release.sh --check      is there a passing Linux record for this source? (the workflows)
#   test-release.sh --no-record  only run the tests, also with uncommitted changes
#
# The record names the source by a hash of its files, not by the commit: it is still valid after a merge that changes
# nothing else, and any other change makes it invalid. On Windows (Git Bash) and macOS the script writes a line of its
# own, which the workflows do not ask for.
#
# This file is the same in every NT repository. What is tested is in release-tests.sh: it runs with the repository as
# its working directory and calls "result <name> <passed> <skipped>" for every suite that passed.
set -uo pipefail
HERE=$(cd "$(dirname "$0")" && pwd)
cd "$HERE" && cd "$(git rev-parse --show-toplevel)" || exit 2
RECORD="$(git -C "$HERE" rev-parse --show-prefix)release-tests.txt"

# The files of the commit with their contents, without the record.
source_hash() {
	git -c core.quotepath=on ls-tree -r HEAD | grep -vF "	$RECORD" | git hash-object --stdin
}

SOURCE=$(source_hash) || exit 2
WRITE=1
case "${1:-}" in
	'') ;;
	--no-record) WRITE= ;;
	--check)
		if line=$(grep -E "^Linux $SOURCE " "$RECORD" 2>/dev/null); then
			echo "Tested: $line"; exit 0
		fi
		echo "No passing tests on Linux for this source ($SOURCE). Run ${RECORD%release-tests.txt}test-release.sh and merge $RECORD." >&2; exit 1 ;;
	*) echo "usage: test-release.sh [--check | --no-record]" >&2; exit 2 ;;
esac

case "$(uname -s)" in
	Linux) SYSTEM=Linux ;;
	Darwin) SYSTEM=macOS ;;
	*) SYSTEM=Windows ;;
esac

if [ -n "$WRITE" ] && [ -n "$(git status --porcelain | grep -vF " $RECORD")" ]; then
	echo "There are uncommitted changes: commit them first, or use --no-record." >&2; exit 2
fi

# Replaces the line of this system; without a result only removes it.
record() {
	[ -n "$WRITE" ] || return 0
	local others
	others=$(grep -vE "^(#|$SYSTEM )" "$RECORD" 2>/dev/null)
	{
		echo "# The tested source, by system. Written by test-release.sh, read by the publishing workflows."
		{ [ -z "$others" ] || echo "$others"; [ -z "${1:-}" ] || echo "$SYSTEM $SOURCE $1"; } | sort
	} > "$RECORD"
}

LOGS=$(mktemp -d)
export LOGS RESULTS="$LOGS/results" SYSTEM DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
: > "$RESULTS"

# A suite that passed. One that ran no test is a failure.
result() {
	if ! [[ "${2:-}" =~ ^[1-9][0-9]*$ && "${3:-0}" =~ ^[0-9]+$ ]]; then
		echo "$1: no test passed" >&2; return 1
	fi
	echo "$1 $2 ${3:-0}" >> "$RESULTS"
	echo "$1: $2 passed, ${3:-0} skipped"
}

# Runs "dotnet test" with the arguments after the name and reports its counts (of every project it ran).
dotnet_test() {
	local name=$1 log="$LOGS/$1.log"; shift
	if ! dotnet test "$@" > "$log" 2>&1 || grep -qE '^Failed! ' "$log"; then
		echo "$name FAILED: $log" >&2
		grep -E '^\s+Failed |^Failed! |error ' "$log" | sort -u | head -20 >&2
		return 1
	fi
	result "$name" "$(sum Passed "$log")" "$(sum Skipped "$log")"
}

# The sum of a count in the summary lines of "dotnet test".
sum() { grep -E '^(Passed|Skipped)! ' "$2" | sed -nE "s/.*[ ,]$1: *([0-9]+).*/\1/p" | awk '{ n += $1 } END { print n + 0 }'; }

# Runs a JavaScript test command and reports its counts (Vitest, Mocha, node --test).
js_test() {
	local name=$1 log="$LOGS/$1.log"; shift
	if ! NO_COLOR=1 "$@" > "$log" 2>&1; then
		echo "$name FAILED: $log" >&2; tail -30 "$log" >&2; return 1
	fi
	result "$name" "$(js_count 'passed|passing' pass "$log")" "$(js_count 'skipped|pending' skipped "$log")"
}
js_count() {
	sed 's/\x1b\[[0-9;]*m//g' "$3" | sed -nE "/^ *Tests +/s/.*[ |]([0-9]+) ($1).*/\1/p; s/^ *([0-9]+) ($1).*/\1/p; s/^(#|ℹ) $2 ([0-9]+)$/\2/p" |
		awk '{ n += $1 } END { print n + 0 }'
}

# Runs a command with its output in a log; shows the end of it when the command fails.
step() {
	local name=$1 log="$LOGS/$1.log"; shift
	echo "$name ..."
	if ! "$@" > "$log" 2>&1; then
		echo "$name FAILED: $log" >&2; tail -20 "$log" >&2; return 1
	fi
}
export -f result dotnet_test sum js_test js_count step

if ! bash -euo pipefail "$HERE/release-tests.sh" || [ ! -s "$RESULTS" ]; then
	echo "FAILED (logs: $LOGS)"
	record
	exit 1
fi

COUNTS=$(awk '{ p += $2; s += $3 } END { print p " passed, " s " skipped" }' "$RESULTS")
echo "$COUNTS, on $SYSTEM. Logs: $LOGS"
record "$COUNTS, $(date -u +%Y-%m-%d)"
[ -z "$WRITE" ] || echo "Recorded in $RECORD. Commit it."
