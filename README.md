<p align="center">
<a href="https://wpf-nt.org/designer"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/banner/banner-dark.svg"><img src="docs/images/banner/banner-light.svg" alt="WPF-NT Designer: one designer, every IDE, every OS. Visual Studio, VS Code and Rider." width="100%"></picture></a>
</p>

# WPF-NT Designer

**Downloads (Visual Studio, VS Code, Rider): [wpf-nt.org](https://wpf-nt.org)**

The visual XAML designer for [WPF-NT](https://github.com/iceteagroup/WPF-NT), the WPF that runs on Windows, macOS,
Linux, Android, iOS and in the browser. Open a window or page in **Visual Studio**, **VS Code** or **Rider** and
design it on the surface; the designer edits the XAML itself, as small text edits. One .NET designer server owns the
document and every decision, a web client (shared/) draws the surface, and a host per IDE (hosts/) embeds it.

![The designer in VS Code: properties, outline, toolbox, data and resources beside the window](docs/images/vscode-designer.png)

## What you get

- **On the surface:** select, move, resize and snap elements, edit grid rows and columns on their rails, a marquee
  selection, zoom, and a split view beside the XAML. A click on a ruler places a snap line of your own, kept in the
  XAML file (`d:SnapLines`).
- **Panels:** properties (with editors, markers and data binding), the outline, the toolbox (what the project
  uses: its WPF NT's controls, WpfNt.Modern's included, its own and those of its packages and referenced projects)
  and a resources panel.
- **Edits are minimal text edits** on the original XAML spans; user XAML is never reformatted.
- **Visual Basic and C# code-behind:** event handlers are created and found in either language.
- **For control vendors:** designers in separate design assemblies on a public API, shipped as a NuGet package
  ([below](#extending-the-designer-the-iceteagroupwpf-ntdesignerextensibility-package)).
- **Copilot (MCP):** each designer server can serve MCP tools that read and edit the open designers.

## Extending the designer: the IceTeaGroup.WPF-NT.Designer.Extensibility package

Control vendors give their controls metadata, adorners, context menus, initializers, smart tag actions and property
editors with the NuGet package `IceTeaGroup.WPF-NT.Designer.Extensibility` (formerly WPF-NT.Designer.Extensibility: the NT
packages are published under the IceTeaGroup.* prefix on nuget.org), built from
[src/WpfNT.Designer.Extensibility](src/WpfNT.Designer.Extensibility). The designers go in a separate design assembly (`<Name>.Design.dll`) that
applications never ship.

- The package's own page: [src/WpfNT.Designer.Extensibility/README.md](src/WpfNT.Designer.Extensibility/README.md).
- The guide: [docs/EXTENSIBILITY.md](docs/EXTENSIBILITY.md); a complete vendor sample: [samples/ThirdPartyControl](samples/ThirdPartyControl).
- The package goes to nuget.org with the Publish workflow (`.github/workflows/publish.yml`, run by hand or by a pushed `v<version>` tag).

A release needs passing tests: run `eng/test-release.sh` on Linux with everything committed and merge the record it writes
(`eng/release-tests.txt`) with the pull request. The Publish and Release workflows' first job looks for the record of exactly this source and runs no
tests itself, so any later change needs a new run. A manual run can go without in an emergency ("Publish without
tests"); a tag can not. `--no-record` only runs the tests; `eng/release-tests.sh` lists them.

## Build and test

Requires the .NET SDK (global.json) and Node.js. WPF NT is the IceTeaGroup.WPF-NT package from nuget.org, restored with
the build (not pinned: the newest, Directory.Packages.props). Build the web client first: the server copies
`shared/web-client/dist` into its `wwwroot` when it builds, and a server built without it has no web client (rebuild
the server after the web client changes):

```bash
cd shared && npm ci && npm run build && cd ..
dotnet build WpfNT.Designer.slnx -c Release
for p in samples/*/*.csproj samples/*/*.vbproj samples/*/*/*.csproj; do dotnet restore "$p"; done  # the tests open them
dotnet test  WpfNT.Designer.slnx -c Release
```

The designer ships no WPF NT: the published server (and so every extension) has none, and loads the WPF NT of the
project it opens (its IceTeaGroup.WPF-NT package, src/WpfNT.Designer.Server/Hosting/ProjectFramework.cs).

Web client and protocol types (shared/, one npm package):

```bash
cd shared && npm ci && npm run typecheck && npm test && npm run build
# end to end against the real server (built after the web client, as above)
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
| SystemDrawing-NT | System.Drawing, fully managed: the drawing engine under the other three | [systemdrawing-nt.org](https://systemdrawing-nt.org) | [iceteagroup/System.Drawing.Managed](https://github.com/iceteagroup/System.Drawing.Managed) |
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

Created by **Gianluca Pivato** and **Alaa Trigui** ([Ice Tea Group](https://iceteagroup.com)), developed together with
**Claude** (Anthropic's AI model). See [AUTHORS.md](AUTHORS.md).

## License

MIT, Copyright (c) Ice Tea Group LLC: see [LICENSE](LICENSE). Third-party code and assets: see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
