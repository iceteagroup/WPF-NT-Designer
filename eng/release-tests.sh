# The release tests of WPF-NT-Designer, run by test-release.sh: the web client, the .NET tests and the VS Code
# extension (in VS Code itself, which the test downloads; on Linux with xvfb).
npm_ci() { step "npm-$1" npm ci --prefix "$2" --no-audit --no-fund; }
in_dir() { (cd "$1" && shift && "$@"); }

step shared-files eng/shared-manifest.sh --check
npm_ci shared shared
npm_ci vscode hosts/vscode
step web-typecheck npm run typecheck --prefix shared
step web-build npm run build --prefix shared
# The samples the tests open without building them need a restore.
for p in samples/*/*.csproj samples/*/*.vbproj samples/*/*/*.csproj; do
	step "restore-$(basename "$p")" dotnet restore "$p"
done
step build dotnet build WpfNT.Designer.slnx -c Release -clp:ErrorsOnly
step protocol dotnet run --project tools/WpfNT.Designer.ProtocolTsGen -c Release --no-build -- shared/protocol-ts/src/protocol.ts --check
step vscode-typecheck npm run typecheck --prefix hosts/vscode
step vscode-build npm run pretest --prefix hosts/vscode

failed=
js_test web npm test --prefix shared || failed=1
for p in tests/*/*.Tests.csproj; do
	dotnet_test "$(basename "$p" .csproj)" "$p" -c Release --no-build --blame-hang-timeout 10m --blame-hang-dump-type none || failed=1
done
export WPFNT_DESIGNER_SERVER="$PWD/src/WpfNT.Designer.Server/bin/Release/net10.0/WpfNT.Designer.Server.dll"
[ "$SYSTEM" != Linux ] || display="xvfb-run -a"
js_test vscode in_dir hosts/vscode ${display:-} node out/test/runTest.js || failed=1
[ -z "$failed" ]
