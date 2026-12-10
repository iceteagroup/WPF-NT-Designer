# wpf-nt-designer

Visual XAML designer for **wpf-nt**: one .NET designer server, a web client (`shared/`), and hosts for Visual
Studio 2026, VS Code and Rider (`hosts/`). The server owns the document and every decision; the client draws the
surface and gives immediate visual feedback.

- **On the surface:** select, move, resize and snap elements, edit grid rows and columns on their rails, a marquee
  selection, zoom, and a split view beside the XAML.
- **Panels:** properties (with editors, markers and data binding), the outline, the toolbox (the project's own
  controls too) and a resources panel.
- **Edits are minimal text edits** on the original XAML spans; user XAML is never reformatted.
- **Visual Basic and C# code-behind:** event handlers are created and found in either language.
- **.NET Framework 4.8 projects:** the designer runs on .NET 10 and opens projects built against WPF NT's net48 build
  (`samples/NetFrameworkControls`): their build is loaded on the designer's .NET, with their packages' .NET builds.
- **For control vendors:** designers in separate design assemblies on a public API (`docs/EXTENSIBILITY.md`,
  `samples/ThirdPartyControl`).
- **Copilot (MCP):** each designer server can serve MCP tools that read and edit the open designers.

## Build and test

Requires the .NET 10 SDK (`global.json`). WPF NT comes from the `WpfNt.Prebuilt` package on GitHub Packages, or from a
local prebuilt folder. The prebuilt committed in `eng/wpfnt-prebuilt/wpfnt-prebuilt.tgz` works without credentials:

```bash
mkdir -p /tmp/pb && tar xzf eng/wpfnt-prebuilt/wpfnt-prebuilt.tgz -C /tmp/pb && export WPFNT_PREBUILT=/tmp/pb/prebuilt
tar xzf eng/wpfnt-prebuilt/wpfnt-prebuilt-net48.tgz -C /tmp/pb   # WPF NT's net48 build, for the net48 sample
dotnet build WpfNT.Designer.slnx -c Release
dotnet test  WpfNT.Designer.slnx -c Release
```

Without `WPFNT_PREBUILT`, restore needs the `github` NuGet source (`nuget.config`) with a personal access token
(`read:packages`). Update the `WpfNt.Prebuilt` version in `Directory.Packages.props` deliberately.

Web client and protocol types (`shared/`, one npm package):

```bash
cd shared && npm ci && npm run typecheck && npm test && npm run build
# end to end against the real server (build the solution first)
DESIGNER_SERVER=$PWD/../src/WpfNT.Designer.Server/bin/Release/net10.0/WpfNT.Designer.Server.dll npm run e2e
```

VS Code extension (`hosts/vscode`, needs the web client and the server built first):

```bash
cd hosts/vscode && npm ci && npm run typecheck && npm run pretest
WPFNT_DESIGNER_SERVER=$PWD/../../src/WpfNT.Designer.Server/bin/Release/net10.0/WpfNT.Designer.Server.dll xvfb-run -a npm test
```

Rider plugin (`hosts/rider`, needs a Java 25 JDK for the Gradle toolchain): `cd hosts/rider && ./gradlew test buildPlugin`.

Visual Studio extension (`hosts/visualstudio`): the C# compiles anywhere, the VSIX only on Windows (msbuild):
`dotnet build hosts/visualstudio/WpfNT.Designer.VisualStudio -c Release`.

Packages with the server bundled:

```bash
eng/publish-server.sh /tmp/designer-server
(cd hosts/vscode && WPFNT_SERVER_PUBLISH=/tmp/designer-server npm run package)      # wpfnt-designer.vsix
(cd hosts/rider && WPFNT_SERVER_PUBLISH=/tmp/designer-server ./gradlew buildPlugin) # build/distributions/*.zip
```

Protocol changes: edit `src/WpfNT.Designer.Protocol`, then

```bash
dotnet run --project tools/WpfNT.Designer.ProtocolTsGen -- shared/protocol-ts/src/protocol.ts
WPFNT_UPDATE_GOLDEN=1 dotnet test tests/WpfNT.Designer.Protocol.Tests   # rewrite fixtures, review the diff
eng/shared-manifest.sh                                                  # after any change under shared/
```

Server in standalone mode (open a `.xaml` file, a built-in sample or a control of a project):

```bash
dotnet run --project src/WpfNT.Designer.Server -- --host standalone --port 0 --file sample:basic [--no-browser]
dotnet build samples/CustomControls
dotnet run --project src/WpfNT.Designer.Server -- --project samples/CustomControls/CustomControls.csproj --file type:CustomControls.Badge
```

The designer uses no P/Invoke, Win32, or stock `System.Windows.Forms` / `PresentationFramework` (enforced by
`tests/WpfNT.Designer.Architecture.Tests`). The server binds to `127.0.0.1` only and requires a host-supplied token.
