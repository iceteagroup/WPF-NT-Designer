#!/usr/bin/env bash
# Copyright (c) Ice Tea Group LLC.
# Licensed under the MIT license.
#
# Writes (or, with --check, verifies) shared.sha256: the SHA-256 of every tracked file under shared/. shared/ is this
# repository's own client; winforms-nt-designer's is separate, so the manifest checks this side only.
#
#   eng/shared-manifest.sh          rewrite shared.sha256
#   eng/shared-manifest.sh --check  fail if shared/ differs from shared.sha256
set -euo pipefail
cd "$(dirname "$0")/.."
manifest=shared.sha256
# sha256sum on Windows (Git Bash) marks files as binary with "*"; the manifest uses the text form on every OS.
# macOS has shasum, not GNU sha256sum, unless coreutils is installed; both print the same lines.
if command -v sha256sum > /dev/null 2>&1; then sha=(sha256sum); else sha=(shasum -a 256); fi
current="$(git ls-files -z shared | LC_ALL=C sort -z | xargs -0 "${sha[@]}" | sed 's/ [*]shared[/]/  shared\//')"
if [[ "${1:-}" == "--check" ]]; then
  if [[ "$current" != "$(cat "$manifest")" ]]; then
    diff <(cat "$manifest") <(echo "$current") || true
    echo "error: shared/ differs from $manifest. Run eng/shared-manifest.sh after changing shared/." >&2
    exit 1
  fi
  echo "shared/ matches $manifest"
else
  echo "$current" > "$manifest"
  echo "wrote $manifest ($(wc -l < "$manifest") files)"
fi
