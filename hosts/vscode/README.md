# WPF NT Designer for VS Code

The VS Code host of the designer. It opens `*.xaml` files in the designer
("Open With…" → WPF NT Designer, the explorer context menu, or the editor title button) and shows the Properties,
Outline, Toolbox, Data and Resources views in the "WPF NT Designer" side bar (its activity bar icon).

## How it works

- `DesignerEditorProvider` (`src/designer.ts`) is a `CustomTextEditorProvider`: the file stays a VS Code
  `TextDocument`, so undo, redo, dirty state, save and git are VS Code's.
- `ServerManager` (`src/server.ts`) starts one designer server per project (the nearest `*.csproj` above the file)
  with `dotnet WpfNT.Designer.Server.dll --host vscode --port 0 --parent-pid <VS Code's extension host>` and a random
  token in `WPFNT_DESIGNER_TOKEN`. Its log goes to the "WPF NT Designer" output channel: its stderr until it is
  up, then the entries of a `log/subscribe` connection of the extension's own at `wpfNT.designer.logLevel`
  (`[warning] Category: message`; a document's load errors name the file, line and kind, never its text; Phase 16r).
- The webview loads the shared web client from `media/client` (copied from `shared/web-client/dist` at build) with a
  strict content security policy and the host configuration as JSON (`shared/web-client/src/host.ts`). It connects
  to the server through `vscode.env.asExternalUri`, so the server can run remotely next to the extension.
- `SourceSync` (`src/sync.ts`) is the extension's own connection to the document: designer edits
  (`document/sourceChanged`) become `WorkspaceEdit`s; buffer changes go back as `document/update`. If the buffer
  moved on since both last agreed, the buffer wins.
- `PanelViewProvider` (`src/panels.ts`): the Properties, Outline, Toolbox, Data and Resources webview views are panel
  clients (Phase 9a) of the active designer's document.
- A server that stops while its designers are open (a crash) is started again and the designers load their documents
  again; if it stops again within a minute, the designer says so and **WPF NT: Reload Designer** starts it. The server
  of a project stops when its last designer closes.
- Theme (Phase 16j): the client follows the body classes VS Code sets (light, dark, high contrast) and lays the colour
  theme's own colours over its tokens, from the `--vscode-*` variables of the webview (`editor.background` and
  `editor.foreground`, `focusBorder` as the accent, the list selection, `panel.border`). A text colour below 4.5:1
  against its background keeps the client's own; high contrast keeps the system colours.
- Ctrl+Z, Ctrl+Y and Ctrl+S pressed on the design surface are left to VS Code's keybindings (the webview passes them
  on), so they run VS Code's undo, redo and save on the buffer (tested with the key pressed in the webview, Phase 16j).

## Running and debugging

The extension designs, creates projects and gives Copilot its MCP tools. Building, running and debugging come from
Microsoft's .NET tooling, which an extension cannot bundle:

- **The .NET SDK, 10 or later** ([download](https://dotnet.microsoft.com/download)). At start the extension checks
  `dotnet --list-sdks` and says when it is missing or older, with **Download .NET**.
- **A C# extension**, for IntelliSense, code navigation and the debugger. At start the extension says when none is
  installed, with **Install C#**: Microsoft's C# extension (`ms-dotnettools.csharp`) in VS Code, the open-source one
  with netcoredbg (`muhammad-sammy.csharp`) in editors that use Open VSX (VSCodium, Cursor), where Microsoft's debugger
  is not licensed. It is not a hard dependency, so the extension still installs there. C# Dev Kit is optional.

**Run and Debug** lists the WPF NT targets (no launch.json needed; **Add Configuration...** writes them into one):

| Target | What runs |
|---|---|
| WPF NT: Windows | The Windows desktop (on Windows) |
| WPF NT: Linux (WSL) | The Linux desktop through WSL 2 and WSLg (on Windows) |
| WPF NT: Linux | The Linux desktop, X11 or Wayland (on Linux) |
| WPF NT: macOS | The macOS desktop (on macOS) |
| WPF NT: Browser | The remote backend; the page opens in the browser once the application listens |
| WPF NT: Headless | No display, MCP on: automated tests and AI agents |

A target builds the project (the active designer's or editor's, else the workspace's application; `"project"` in
launch.json chooses one) with `dotnet build`, then starts it under the C# extension's debugger with the variable that
picks the backend. `"mcp"`, `"env"` and `"args"` add to it. **F5** in a designer starts the selected launch.json
configuration, or the system's own desktop when there is none; **Ctrl+F5** runs without debugging.

Linux (WSL) runs the assembly built on Windows inside WSL, under the .NET debugger installed there. It checks WSL first and
offers to install what is missing in a terminal: WSL itself (`wsl --install`), the .NET runtime in WSL (dotnet-install)
and the debugger in WSL (`~/vsdbg`). Without WSLg it offers `wsl --update`.

## Templates

The extension bundles the WPF NT project and item templates (IceTeaGroup.WPF-NT.Templates, the `dotnet new` templates) and installs them
when it starts, if no IceTeaGroup.WPF-NT.Templates or an older one is installed (`wpfNT.designer.installTemplates`, on by default; the
output channel says what was installed). Then:

- **WPF NT: New Project...** (Command Palette): pick the template (app, libraries, UI tests), for the app the UI and
  the platforms (Android, iOS, browser), a folder and a name; the project is created with `dotnet new` and can be opened
  or added to the workspace.
- **WPF NT: New Item...** (Command Palette, or a folder's context menu in the Explorer): pick the item, name it; it
  takes the project's namespace and opens.
- **WPF NT: Install Templates** installs the bundled pack again.
- C# Dev Kit's **.NET: New Project...** and the terminal (`dotnet new wpf-nt -n MyApp`, `dotnet new wpf-nt-window -n Window2`) list the
  same templates once they are installed.

The pack is not in the repository: `python3 hosts/visualstudio/fetch-templates.py --out hosts/vscode/templates` gets it
(the newest on nuget.org) before `npm run package`; CI does that.

## Settings

| Setting | Default | |
| --- | --- | --- |
| `wpfNT.designer.serverPath` | (bundled) | `WpfNT.Designer.Server.dll` or the server executable. Empty: `WPFNT_DESIGNER_SERVER`, else the server in the package (`server/`). |
| `wpfNT.designer.dotnetPath` | `dotnet` | The `dotnet` used to run the server. |
| `wpfNT.designer.logLevel` | `Information` | The server's log level (Warning, Information, Debug). |
| `wpfNT.designer.mcp` | `true` | The designer's MCP tools for Copilot and other agents, the WPF NT docs' MCP server, and the wpf-nt agent skill. |
| `wpfNT.designer.snapToGrid` | `false` | Moves and resizes snap to the grid (the designer toolbar's Snap to gridlines). |
| `wpfNT.designer.snapToSnapLines` | `true` | Moves and resizes snap to nearby controls' edges, margins and baselines (Snap to snaplines). |
| `wpfNT.designer.showGrid` | `false` | The artboard shows the snapping grid (Show snapping grid). |
| `wpfNT.designer.gridSize` | `8` | The grid's spacing in design units, 2 to 100. |
| `wpfNT.designer.viewBadge` | `true` | A badge on the XAML views the designer opens (Window, Page, UserControl roots) in the Explorer and on their tabs. |
| `wpfNT.designer.installTemplates` | `true` | Installs the bundled IceTeaGroup.WPF-NT.Templates pack when none or an older one is installed. |

serverPath, dotnetPath, logLevel and mcp are read when a server starts: after a change the extension offers to restart
the running servers (open designers load their documents again). The settings' old names (`wpfntDesigner.serverPath`,
`dotnetPath`, `logLevel`) are still read when the new ones are not set.

The four snapping settings and the designer toolbar's buttons follow each other: a server starts with the settings, a
change of a setting reaches the running servers, and a button writes its new value back to the user settings.

## Build and test

```bash
cd shared && npm ci && npm run build && cd ..          # the web client
dotnet build WpfNT.Designer.slnx -c Release             # the server
cd hosts/vscode && npm ci && npm run typecheck && npm run pretest
WPFNT_DESIGNER_SERVER=$PWD/../../src/WpfNT.Designer.Server/bin/Release/net10.0/WpfNT.Designer.Server.dll xvfb-run -a npm test
```

Package (`.vsix` with the server bundled; needs the .NET runtime on the user's machine):

```bash
eng/publish-server.sh /tmp/designer-server                       # from the repository root
cd hosts/vscode && WPFNT_SERVER_PUBLISH=/tmp/designer-server npm run package   # wpfnt-designer.vsix
xvfb-run -a node out/test/runTest.js                             # the tests again, against the bundled server
```

`npm test` downloads VS Code (1.101.2 by default, `VSCODE_TEST_VERSION` to change it) into `.vscode-test/` and runs
the mocha suite in `test/suite` against a copy of `test/fixture`. Without a display on Linux run it under `xvfb-run`.

To try it by hand, open `hosts/vscode` in VS Code, set `WPFNT_DESIGNER_SERVER` (or the `serverPath` setting) and
press F5 ("Run Extension" with `--extensionDevelopmentPath`).

## MCP (Copilot)

With `wpfNT.designer.mcp` on (VS Code 1.101 or later), each designer server starts with its MCP endpoint and the
extension offers it to Copilot as "WPF NT Designer" (`mcpServerDefinitionProviders`), with the session token as a
bearer header. Copilot can then read and edit the open designers through the designer's tools. The setting reaches servers started after the change.

## Manual test: Remote SSH and WSL

The extension is a workspace extension (`extensionKind: workspace`): over Remote SSH and WSL it runs on the remote
side with the server, and only the webviews run locally. Check after changes to `src/webview.ts` or `src/server.ts`:

1. Build as above on the remote machine (Linux over SSH, or inside the WSL distribution), with the .NET SDK.
2. Connect VS Code to it (Remote-SSH: Connect to Host…, or WSL: Connect to WSL) and open the repository folder.
3. Open `hosts/vscode` in that remote window and press F5 ("Run Extension", `.vscode/launch.json`): the development
   extension runs on the remote side. Set `wpfNT.designer.serverPath` in the **Remote** settings of the extension
   development window to the built `WpfNT.Designer.Server.dll` (a packaged extension comes with Phase 13).
4. Open `samples/…/*.xaml` with "Open With…" → WPF NT Designer. Expect: the surface renders (frames arrive through the
   forwarded port: the Ports view lists it), selection and drags work, the Properties/Outline/Toolbox views follow
   the selection, an edit in the designer appears in the text editor ("Show XAML Source") and marks the file dirty,
   Ctrl+Z in either undoes it, and Ctrl+S saves the file on the remote machine.
5. Close the window: the server process on the remote machine exits (`--parent-pid`).

Known: the webview connects to `asExternalUri`'s forwarded address; if a corporate proxy blocks local forwarded
ports, the designer shows "Could not connect to the designer server".

A run needs: a WSL distribution (or any SSH host) with the .NET SDK, `sshd` on it for
Remote SSH, VS Code with the Remote-SSH and WSL extensions, then the steps above.
