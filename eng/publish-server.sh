#!/usr/bin/env bash
# Copyright (c) Ice Tea Group LLC.
# Licensed under the MIT license.
#
# Publishes the designer server (framework-dependent, portable: one build for every OS, needs the .NET 10 runtime)
# with the web client into a folder that the IDE packages bundle as server/ (hosts/vscode, hosts/rider).
# Usage: eng/publish-server.sh <output-folder>
set -euo pipefail
out="${1:?usage: eng/publish-server.sh <output-folder>}"
root="$(cd "$(dirname "$0")/.." && pwd)"
if [ ! -f "$root/shared/web-client/dist/main.js" ]; then
  echo "The web client is not built: run 'npm ci && npm run build' in shared/ first." >&2
  exit 1
fi
rm -rf "$out"
dotnet publish "$root/src/WpfNT.Designer.Server/WpfNT.Designer.Server.csproj" -c Release -o "$out" --nologo -v quiet
rm -f "$out"/*.pdb "$out"/wwwroot/*.map
test -f "$out/WpfNT.Designer.Server.dll" && test -f "$out/wwwroot/main.js"
echo "designer server published to $out ($(du -sh "$out" | cut -f1))"
