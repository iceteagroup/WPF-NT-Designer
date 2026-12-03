# WPF NT Designer for Rider

The Rider host of the designer: a **Designer** tab beside the text editor of
`*.xaml` files, and **WPF NT Properties**, **WPF NT Outline** and **WPF NT Toolbox** tool windows.

## How it works

- **Backend** (`src/dotnet/WpfNT.Designer.Rider`, ReSharper SDK, net472): `DesignerServerHost` answers the
  frontend's `startServer` call (rd model in `protocol/`): it finds the project that contains the file through
  Rider's project model and starts one designer server per project with `ServerLauncher`
  (`dotnet WpfNT.Designer.Server.dll --host rider --port 0 --parent-pid <backend> [--project …]`, a random token in
  `WPFNT_DESIGNER_TOKEN`).
- **Frontend** (`src/rider/main/kotlin`): `DesignerFileEditorProvider` adds the Designer tab
  (`PLACE_AFTER_DEFAULT_EDITOR`); `DesignerBrowser` shows the web client in JCEF, loaded from the server itself
  (`http://127.0.0.1:<port>/?token=…&host=rider&theme=dark&colors=…&file=…`), installs `designerHostBridge` (a
  `JBCefJSQuery`) and passes theme changes to `designerHostApi.setTheme`. `colors` (Phase 16j) carries the look and
  feel's panel background, label text, focus colour, list selection and border (`UIUtil`, `JBUI`, `JBColor`); the
  client lays them over its own tokens when their text keeps 4.5:1 contrast. When the client reports the document it
  opened, `DocumentSync` attaches its own connection and keeps the IntelliJ `Document` and the server equal as in VS
  Code: designer edits become undoable write commands, document changes go back as `document/update`, and
  the document wins a race. Rider owns undo, redo and save; the client leaves those keys to it.
- **Server log** (`ServerLog.kt`, Phase 16r): a connection of the plugin's own sends `log/subscribe` and writes the
  server's warnings and errors to Rider's log (idea.log, category "WPF NT Designer") in the `HostLog` format of
  hosts/common. Not tried in Rider.
- **Tool windows** (`DesignerToolWindows.kt`): panel pages of the client (Phase 9a) attached to the active designer.

## Build and test

Needs the .NET SDK (backend), a Java 25 JDK for the Gradle toolchain (Rider 2026.3's classes are Java 25) and about
20 GB of disk for the Rider platform that Gradle downloads.

```bash
cd hosts/rider
./gradlew test buildPlugin          # rd model, backend (dotnet build), frontend, unit tests, plugin zip
ls build/distributions/             # wpfnt-designer-rider-<version>.zip
```

If Gradle does not find a Java 25 JDK, point it at one: `org.gradle.java.installations.paths=/path/to/jdk25` in
`~/.gradle/gradle.properties`. The backend's `ServerLauncher` is also compiled into
`tests/WpfNT.Designer.Server.Tests` and tested against the real server there.

**Settings | Tools | WPF NT Designer** (Phase 16j, `DesignerConfigurable`): the designer server (a file chooser; empty
means the bundled server), the MCP endpoint, and the snapping options (snap to gridlines, snap to snaplines, show the
snapping grid, grid size 2–100). They are stored in the same `PropertiesComponent` keys as before
(`wpfnt.designer.serverPath`, `wpfNT.designer.mcp`, `wpfNT.designer.snapToGrid`, `snapToSnapLines`, `showGrid`,
`gridSize`), so nothing migrates. The server path and MCP reach servers started afterwards (reopen the designers); a
new server starts with the snapping options, Apply sends them to the running servers, and a toolbar button's change
is written back to the settings and passed on to the other servers (`SnapSync`).

The designer server is found through that setting, else `WPFNT_DESIGNER_SERVER`, else the server bundled in the plugin
(`server/`). To bundle it:

```bash
eng/publish-server.sh /tmp/designer-server          # from the repository root
cd hosts/rider && WPFNT_SERVER_PUBLISH=/tmp/designer-server ./gradlew buildPlugin
```

## Interactive testing

Waits for Phase 13 (plan): `./gradlew runIde` starts Rider with the plugin; open a solution with a WPF NT project,
open a `.xaml` file and switch to the Designer tab. Check: the surface renders; selection, drags and the tool windows
stay in sync; an edit in the designer appears in the text tab and Ctrl+Z undoes it; Ctrl+S saves; switching Rider's
theme switches the designer's chrome.
