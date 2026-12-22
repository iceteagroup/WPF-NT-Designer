# WPF NT Designer for Visual Studio

The Visual Studio host of the designer, for Visual Studio 2026
(`[18.0,19.0)`; Visual Studio 2022 is left out until it is tried). Open a `.xaml` file with **Open With… > WPF NT Designer**; the **WPF NT Properties**, **WPF NT
Outline** and **WPF NT Toolbox** tool windows open with the first designer (and from View > Other Windows).

## How it works

- `DesignerEditorFactory` registers for `.xaml` with a low priority, so the other editors stay the default and the
  designer is offered in "Open With". Its document data is the file's **text buffer** (`IVsTextLines`), shared with a
  text editor on the same file: the Running Document Table, dirty state, save and undo stay Visual Studio's.
- `DesignerPane` shows the web client in **WebView2**, loaded from the designer server (`--host vs`, like Rider) with `host=vs` and the theme (from the tool window background) in the URL, with the theme's environment
  colours in `colors` (Phase 16j: tool window background and text, `AccentMedium`, the system highlight and the tool
  window border, through `VSColorTheme.GetThemedColor`), so tinted themes colour the designer's chrome. The client
  posts messages with `chrome.webview.postMessage`; theme changes go to `designerHostApi.setTheme(theme, colors)`.
- `ServerManager` starts one server per project (`EnvDTE` finds the project) with the shared `ServerLauncher`
  (`hosts/common`), `--parent-pid` of devenv, so closing Visual Studio stops it. The server is
  `WPFNT_DESIGNER_SERVER`, else the one bundled in the VSIX (`server\`). Its log goes to the "WPF NT Designer" output
  pane: its stderr until it is up, then its warnings and errors from a `log/subscribe` connection of the extension's
  own (`HostLog`, hosts/common; Phase 16r). Not tried in Visual Studio: type-checked on Linux only.
- `BufferSync` keeps the text buffer and the server equal: designer edits become one text edit each in the
  buffer's undo history; buffer changes go back as `document/update`; the buffer wins a race. WebView2 keeps the keys,
  so the client sends Ctrl+Z / Ctrl+Y / Ctrl+S as `command` messages, which run the buffer's undo history and the
  RDT save.
- `PanelToolWindows` are panel pages of the client (Phase 9a) attached to the active designer's document.
- `DesignerOptions` are the options (Tools > Options > WPF NT Designer). Visual Studio's Options page shows them from
  `registration.json`; `UnifiedOptions` fills `DesignerOptions` from it, follows its changes, and copies once the values the
  older Options dialog saved. With the older dialog turned on in Visual Studio, `DesignerOptions` is its page.

## Build

The C# compiles on any OS against the VS SDK reference assemblies (`dotnet build`); the VSIX itself (pkgdef,
`.vsct`, packaging) needs Windows, where `Microsoft.VSSDK.BuildTools` runs:

```powershell
eng/publish-server.sh $env:TEMP/designer-server      # from Git Bash or WSL; or take CI's designer-server artifact
$env:WPFNT_SERVER_PUBLISH = "$env:TEMP\designer-server"
msbuild hosts/visualstudio/WpfNT.Designer.VisualStudio/WpfNT.Designer.VisualStudio.csproj /restore /p:Configuration=Release
```

CI builds the VSIX on `windows-2025` and uploads it (`wpfnt-designer-visualstudio`).

### Templates

The VSIX bundles the template pack IceTeaGroup.WPF-NT.Templates (`ProjectTemplates\`) with `Templates.pkgdef`, which registers that folder
with Visual Studio's template engine: File > New > Project lists the WPF NT app, class library, user and custom control libraries and UI tests; Add > New Item lists window, page, user control, custom control, resource dictionary, markup window and PDF viewer window, without `dotnet new install`.
The templates are those of `dotnet new` (WPF-NT's `templates/README.md`), with the app's options (theme, MCP, UI,
Android, iOS, browser) in the New Project dialog. Before building the VSIX, get the pack:

```bash
python hosts/visualstudio/fetch-templates.py                         # the newest on nuget.org
python hosts/visualstudio/fetch-templates.py --pack-from ../WPF-NT     # or packed from a WPF-NT checkout
```

It goes to `hosts/visualstudio/templates` (`WPFNT_TEMPLATES` names another folder). Without a pack the build warns and the VSIX
has no templates; `RequireTemplatePack=true` (CI) makes that an error.

## Testing (Windows)

Open a `.xaml` file with **Tools > Open in WPF NT Designer** (or **Open in WPF NT Designer** on the file in Solution
Explorer, or **Open With… > WPF NT Designer**). From the Command Window or automation:
`Tools.OpeninWPFNTDesigner C:\path\View.xaml`. The designer's XAML button opens Visual Studio's text editor on the same
buffer, beside the designer.

Phase 15d ran the plan's done-when in Visual Studio Professional 2026 (18.0) on Windows 11 x64, without clicking by hand:

1. Build the VSIX (above, `Debug`) and install it into the experimental instance:
   `VSIXInstaller.exe /q /rootSuffix:Exp WpfNT.Designer.VisualStudio.vsix`, then `devenv /rootsuffix Exp /updateconfiguration`.
2. Start `devenv /rootsuffix Exp` with `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9333`, so the
   designer's WebView2 pages can be driven with Playwright over CDP (`shared/web-client/e2e-vs/drive.mjs`).
3. Through DTE (the Running Object Table entry `!VisualStudio.DTE.18.0:<pid>`): run `Tools.OpeninWPFNTDesigner` on a copy
   of `tests/WpfNT.Designer.Server.Tests/Editing/Form.xaml`.
4. Checked: the server starts with `--host vs --parent-pid <devenv>`; the designer and the WPF NT Toolbox, Outline and
   Properties tool windows load; a designer edit (`drive.mjs nudge`) makes the document dirty in Visual Studio and leaves
   the file alone; Ctrl+S in the designer (`drive.mjs save`) saves through Visual Studio; Ctrl+Z (`drive.mjs undo`) undoes
   it in the buffer; the XAML button (`drive.mjs source`) opens the text editor beside the designer; an edit in the text
   editor reaches the designer (`drive.mjs selectButton` reads it in the Properties tool window); closing Visual Studio
   (its main window) stops the server and its surface host.

Phase 15e switched the theme (Dark to Light) with a designer open: the designer and the Properties tool window
re-themed at once. Phase 15h tried Edit Current on a template in a resource dictionary (the dictionary's designer opens
inside the template, also when it is open already). Visual Studio 2022 (17.x) is not a
target: to add it, try these steps in 2022 and widen the manifest's range to `[17.0,19.0)`. arm64 Windows
stays a target without a test, by the owner's decision.
