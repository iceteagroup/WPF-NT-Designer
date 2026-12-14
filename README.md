# WPF-NT Designer

**Downloads (Visual Studio, VS Code, Rider): [wpf-nt.org](https://wpf-nt.org)**

Visual XAML designer for [WPF-NT](https://github.com/iceteagroup/WPF-NT): one .NET designer server, a web client (shared/), and hosts for Visual
Studio 2026, VS Code and Rider (hosts/). The server owns the document and every decision; the client draws the
surface and gives immediate visual feedback.

- **On the surface:** select, move, resize and snap elements, edit grid rows and columns on their rails, a marquee
  selection, zoom, and a split view beside the XAML.
- **Panels:** properties (with editors, markers and data binding), the outline, the toolbox (the project's own
  controls too) and a resources panel.
- **Edits are minimal text edits** on the original XAML spans; user XAML is never reformatted.
- **Visual Basic and C# code-behind:** event handlers are created and found in either language.
- **For control vendors:** designers in separate design assemblies on a public API (docs/EXTENSIBILITY.md,
  samples/ThirdPartyControl).
- **Copilot (MCP):** each designer server can serve MCP tools that read and edit the open designers.

## Build and test

Requires the .NET SDK (global.json). WPF NT comes from the WpfNt.Prebuilt package on GitHub Packages, or from a
local prebuilt folder. The prebuilt committed in eng/wpfnt-prebuilt/wpfnt-prebuilt.tgz works without credentials:

```bash
mkdir -p /tmp/pb && tar xzf eng/wpfnt-prebuilt/wpfnt-prebuilt.tgz -C /tmp/pb && export WPFNT_PREBUILT=/tmp/pb/prebuilt
dotnet build WpfNT.Designer.slnx -c Release
dotnet test  WpfNT.Designer.slnx -c Release
```

Without WPFNT\_PREBUILT, restore needs the github NuGet source (nuget.config) with a personal access token
(read:packages). Update the WpfNt.Prebuilt version in Directory.Packages.props deliberately.

Web client and protocol types (shared/, one npm package):

```bash
cd shared && npm ci && npm run typecheck && npm test && npm run build
# end to end against the real server (build the solution first)
DESIGNER_SERVER=$PWD/../src/WpfNT.Designer.Server/bin/Release/net10.0/WpfNT.Designer.Server.dll npm run e2e
```

VS Code extension (hosts/vscode, needs the web client and the server built first):

```bash
cd hosts/vscode && npm ci && npm run typecheck && npm run pretest
WPFNT_DESIGNER_SERVER=$PWD/../../src/WpfNT.Designer.Server/bin/Release/net10.0/WpfNT.Designer.Server.dll xvfb-run -a npm test
```

Rider plugin (hosts/rider, needs a Java 25 JDK for the Gradle toolchain): `cd hosts/rider && ./gradlew test buildPlugin`.

Visual Studio extension (hosts/visualstudio): the C# compiles anywhere, the VSIX only on Windows (msbuild):
`dotnet build hosts/visualstudio/WpfNT.Designer.VisualStudio -c Release`.

Packages with the server bundled:

```bash
eng/publish-server.sh /tmp/designer-server
(cd hosts/vscode && WPFNT_SERVER_PUBLISH=/tmp/designer-server npm run package)      # wpfnt-designer.vsix
(cd hosts/rider && WPFNT_SERVER_PUBLISH=/tmp/designer-server ./gradlew buildPlugin) # build/distributions/*.zip
```

Protocol changes: edit src/WpfNT.Designer.Protocol, then

```bash
dotnet run --project tools/WpfNT.Designer.ProtocolTsGen -- shared/protocol-ts/src/protocol.ts
WPFNT_UPDATE_GOLDEN=1 dotnet test tests/WpfNT.Designer.Protocol.Tests   # rewrite fixtures, review the diff
eng/shared-manifest.sh                                                  # after any change under shared/
```

Server in standalone mode (open a .xaml file, a built-in sample or a control of a project):

```bash
dotnet run --project src/WpfNT.Designer.Server -- --host standalone --port 0 --file sample:basic [--no-browser]
dotnet build samples/CustomControls
dotnet run --project src/WpfNT.Designer.Server -- --project samples/CustomControls/CustomControls.csproj --file type:CustomControls.Badge
```

The designer uses no P/Invoke, Win32, or stock System.Windows.Forms / PresentationFramework (enforced by
tests/WpfNT.Designer.Architecture.Tests). The server binds to 127.0.0.1 only and requires a host-supplied token.

## The NT family

| Project | What it is | Website | Source |
|---|---|---|---|
| SystemDrawing-NT | System.Drawing, fully managed: the drawing engine under the other three | [system-drawing.org](https://system-drawing.org) | [iceteagrouplab/System.Drawing.Managed](https://github.com/iceteagrouplab/System.Drawing.Managed) |
| WinForms-NT | Windows Forms on every platform | [winforms-nt.org](https://winforms-nt.org) | [iceteagroup/WinForms-NT](https://github.com/iceteagroup/WinForms-NT) |
| WPF-NT | WPF on every platform | [wpf-nt.org](https://wpf-nt.org) | [iceteagroup/WPF-NT](https://github.com/iceteagroup/WPF-NT) |
| MAUI-NT | .NET MAUI on every platform, every control drawn | [maui-nt.org](https://maui-nt.org) | [iceteagroup/MAUI-NT](https://github.com/iceteagroup/MAUI-NT) |

Tools for each framework:

| | WinForms-NT | WPF-NT | MAUI-NT |
|---|---|---|---|
| Visual designer | [WinForms-NT-Designer](https://github.com/iceteagroup/WinForms-NT-Designer) | **WPF-NT-Designer** (this repository) | [MAUI-NT-Designer](https://github.com/iceteagroup/MAUI-NT-Designer) |
| PDF viewer | [WinForms-NT.PdfViewer](https://github.com/iceteagroup/WinForms-NT.PdfViewer) | [WPF-NT.PdfViewer](https://github.com/iceteagroup/WPF-NT.PdfViewer) | [MAUI-NT.PdfViewer](https://github.com/iceteagroup/MAUI-NT.PdfViewer) |

Benchmarks of the drawing engine: [SDM-Benchmarks](https://github.com/iceteagroup/SDM-Benchmarks).

## Authors

Created by **Gianluca Pivato** ([Ice Tea Group](https://iceteagroup.com)), developed together with **Claude**
(Anthropic's AI model). See [AUTHORS.md](AUTHORS.md).

## License

MIT, Copyright (c) Ice Tea Group LLC: see [LICENSE](LICENSE). Third-party code and assets: see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
