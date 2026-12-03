#!/usr/bin/env bash
# Copyright (c) Ice Tea Group LLC.
# Licensed under the MIT license.
#
# Compares this repository's shared/ with a winforms-nt-designer clone's. Both sides are hashed the way
# eng/shared-manifest.sh writes shared.sha256 (the tracked files under shared/, as they are on disk), so a stale
# manifest on either side cannot hide a difference; a stale shared.sha256 is reported as a note.
# It is a report: the two are kept separate; no CI job runs it.
#
#   eng/compare-shared.sh <path to a winforms-nt-designer clone>
#
# Exit status: 0 when shared/ is the same on both sides, 1 when it differs, 2 on a usage error.
set -euo pipefail

if [[ $# -ne 1 ]]; then
  echo "usage: eng/compare-shared.sh <path to a winforms-nt-designer clone>" >&2
  exit 2
fi
if [[ ! -d "$1/shared" ]]; then
  echo "error: $1 has no shared/ directory" >&2
  exit 2
fi
other="$(cd "$1" && pwd)"
here="$(cd "$(dirname "$0")/.." && pwd)"
if ! git -C "$other" rev-parse --is-inside-work-tree > /dev/null 2>&1; then
  echo "error: $other is not a git working tree (the files compared are the tracked ones)" >&2
  exit 2
fi

# macOS has shasum, not GNU sha256sum, unless coreutils is installed; both print the same lines.
if command -v sha256sum > /dev/null 2>&1; then sha=(sha256sum); else sha=(shasum -a 256); fi

# The manifest of one side, in shared-manifest.sh's format ("<sha256>  shared/<path>", sorted by path).
manifest() {
  (cd "$1" && git ls-files -z shared | LC_ALL=C sort -z | xargs -0 "${sha[@]}" | sed 's/ [*]shared[/]/  shared\//')
}

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
manifest "$here" > "$work/here"
manifest "$other" > "$work/other"

for side in here other; do
  root="$here"; [[ $side == other ]] && root="$other"
  if [[ -f "$root/shared.sha256" ]] && ! cmp -s "$root/shared.sha256" "$work/$side"; then
    echo "note: $root/shared.sha256 does not match its shared/ (run eng/shared-manifest.sh there)"
  fi
done

# "<path> <hash>" per line, sorted by path, for join.
awk '{ print $2, $1 }' "$work/here" | LC_ALL=C sort > "$work/here.byPath"
awk '{ print $2, $1 }' "$work/other" | LC_ALL=C sort > "$work/other.byPath"
changed="$(LC_ALL=C join "$work/here.byPath" "$work/other.byPath" | awk '$2 != $3 { print $1 }')"
onlyHere="$(LC_ALL=C join -v 1 "$work/here.byPath" "$work/other.byPath" | awk '{ print $1 }')"
onlyOther="$(LC_ALL=C join -v 2 "$work/here.byPath" "$work/other.byPath" | awk '{ print $1 }')"

if [[ -z "$changed$onlyHere$onlyOther" ]]; then
  echo "no difference: shared/ is the same in $here and $other ($(wc -l < "$work/here" | tr -d ' ') files)"
  exit 0
fi
for f in $changed; do echo "differs: $f"; done
for f in $onlyHere; do echo "only in $here: $f"; done
for f in $onlyOther; do echo "only in $other: $f"; done
echo "shared/ differs ($(printf '%s\n' $changed $onlyHere $onlyOther | wc -l | tr -d ' ') files)"
exit 1
