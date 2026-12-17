---
name: wpf-nt
description: Build, change, run and fix WPF NT apps (WPF on Windows, macOS, Linux, Android, iOS and the browser). Use for projects that reference IceTeaGroup.WPF-NT, the wpf-nt dotnet new templates, XAML windows open in the WPF NT designer, themes, modern controls, fluent markup and the wpf_ designer tools. Rule: do not edit the project's .xaml files with your file editing tools; change them with the wpf_ designer MCP tools (wpf_apply, or wpf_write_source for markup, then wpf_save).
---

<!-- Installed by the WPF NT designer, which replaces this file when it changes. To keep your own edits, copy the folder under another name. -->

# Building WPF NT apps

WPF NT is WPF from the dotnet/wpf sources, running on Windows, macOS, Linux, Android, iOS and in the browser
(WebAssembly). An app is a plain .NET project with `<TargetFramework>net10.0</TargetFramework>` (not
`net10.0-windows`) that gets WPF NT from one NuGet package, `IceTeaGroup.WPF-NT`. App.xaml, windows, pages, user
controls, bindings and styles work as in WPF on Windows. Docs: https://wpf-nt.org.

## Tools

Three MCP servers can be connected. Pick by what you need:

| Server | What it is for |
|---|---|
| `wpf-nt-designer` (tools `wpf_*`) | See and change the XAML documents open in the WPF NT designer: add, move and delete elements, set properties and bindings, wire events, render, check, save. |
| `wpf-nt-docs` (`https://wpf-nt.org/mcp`: `search_docs`, `read_doc`, `list_docs`) | The WPF NT documentation and API reference: themes, modern controls, markup, platforms, compatibility. Search it before guessing a WPF NT API. |
| `wpf-nt` (the runner: `wpf-nt mcp`) | Drive a running app: launch it (headless too), read the element tree and properties, click, type, take screenshots, read exceptions. The app template's `.mcp.json` registers it. Install the runner with `dotnet tool install -g IceTeaGroup.WPF-NT.Runner --prerelease`. |

## New projects and items

Install the templates once: `dotnet new install IceTeaGroup.WPF-NT.Templates`.

| Short name | Creates |
|---|---|
| `wpf-nt` | An app: one project for Windows, macOS and Linux, with optional Android, iOS and browser heads |
| `wpf-nt-lib` | A class library |
| `wpf-nt-usercontrollib` | A user control library (XAML compiled by the markup compiler) |
| `wpf-nt-customcontrollib` | A custom (lookless) control library, styles in Themes/Generic.xaml |
| `wpf-nt-test` | xUnit UI tests on the headless platform (`--app <path to .csproj>` references the app) |
| `wpf-nt-window`, `wpf-nt-page`, `wpf-nt-usercontrol` | A XAML item with code-behind that opens in the designer |
| `wpf-nt-markupwindow` | A window written in fluent markup (C#, no XAML) |
| `wpf-nt-resourcedictionary` | A resource dictionary |
| `wpf-nt-customcontrol` | A custom control and its default style (merge it into Themes/Generic.xaml) |
| `wpf-nt-pdfwindow` | A window with the PDF viewer (adds IceTeaGroup.WPF-NT.PdfViewer) |

Run item templates inside the project folder with `-n <Name>`; they take the project's root namespace.

App options (`dotnet new wpf-nt -n MyApp ...`):

- `--theme None|System|Light|Dark|Native|Android|iOS|Bootstrap|Breeze` (default `None`, the classic WPF look): the
  `ThemeMode` set in App.xaml.
- `--ui designer|markup` (default `designer`): MainWindow.xaml with code-behind, or a fluent markup MainWindow.cs.
- `--mcp debug|always|off` (default `debug`): calls `EnableMcp()` in the App constructor (desktop only) in Debug
  builds, always, or never, so the `wpf-nt` runner can drive the app.
- `--android`, `--ios`, `--browser`: add a head project (`MyApp.Android`, `MyApp.iOS`, `MyApp.Browser`) that compiles
  the main project's sources and XAML. Android and iOS need their workloads.
- `--reference package|sdk` (default `package`): a `PackageReference` to IceTeaGroup.WPF-NT, or the MSBuild project
  SDK `Sdk="IceTeaGroup.WPF-NT"` with its version in global.json. The heads always use the SDK.
- `--nt-version <version>|float` (default `float`: `Version="*-*"`, the newest prerelease).

Prefer the templates over writing project files by hand. To add WPF NT to an existing project:
`<PackageReference Include="IceTeaGroup.WPF-NT" Version="*-*" />`, target `net10.0`, and remove `UseWPF` and the
`-windows` target framework. A project made for Microsoft's WPF can instead keep everything and change only its
Sdk line to `IceTeaGroup.WPF-NT/<version>`. A class library with XAML that uses the package sets
`<WpfNtXaml>true</WpfNtXaml>`.

## The designer's files

- The designer owns the XAML of the project's windows, pages, user controls and resource dictionaries. Change a
  .xaml file with the `wpf_*` tools, not with your file editing tools, not even a one-line change: the designer checks
  each edit against the live element tree and writes the XAML itself; an edit to the file races the designer's and is
  overwritten on its next save.
- A .xaml file that is not open: open it with `wpf_open_document`, then change it. When the tools say no designer is
  running, ask the user to open the file in the WPF NT designer; do not fall back to editing the file. A new XAML file
  comes from the item templates (`dotnet new`), then opens in the designer.
- Call `wpf_get_context` first when the user says "this", "here" or "the selected element". Elements are named by
  `x:Name` or outline id (`e3`); values are XAML attribute text.
- Build a layout with `wpf_apply` (many operations, one undo step, `$refs` to added elements), or `wpf_write_source`
  when markup is simpler (styles, templates, resources, a whole layout). Use `wpf_get_data_context` and the
  `set_binding` operation for bindings, `wpf_list_resources` for resources.
- After a change, fix what `wpf_check` reports (load errors, unknown types, broken bindings, overlaps), look with
  `wpf_render`, then `wpf_save`. The XAML reaches the disk only with `wpf_save`.
- Event handlers: `wpf_set_event` writes the attribute and adds the handler stub to the `x:Class` code-behind (C# or
  Visual Basic; on disk at once, or in the IDE's unsaved buffer when the file is open in an IDE designer, saved by
  `wpf_save`); write the handler's body there.
- Code-behind, view models and other .cs files are normal source: edit them directly. Fluent markup windows are C#
  and do not open in the designer.
- The designer's toolbox shows what the project references: WPF NT's controls, the modern controls, the project's
  own controls and those of its packages. Build the project after adding a control so the designer sees it.

## Themes

Set `ThemeMode` on the Application (every window) or one Window:

```xml
<Application ThemeMode="Native" ... />   <!-- Android on Android, iOS on Apple devices, Breeze on KDE, Fluent elsewhere -->
```

Modes: `None` (Aero2, the default), Fluent's `System`, `Light`, `Dark`, and the WPF NT families `Android`, `iOS`,
`Bootstrap`, `Breeze`, each also as `.Light` or `.Dark` (`Bootstrap.Dark`). A family without a suffix follows the
system's light or dark setting. In code: `Application.Current.ThemeMode = new ThemeMode("Bootstrap.Dark");`
(`ThemeMode` is WPF's experimental API: suppress `WPF0001`). `WPFNT_THEME` overrides the theme at startup.

Every theme defines the same keyed styles with Fluent's names (`AccentButtonStyle`, `SubtleButtonStyle`, ...): use
them with `{DynamicResource}` so the look follows a theme switch. Custom themes are JSON definitions that extend
Bootstrap or Breeze, made with the theme builder, registered with `WpfNt.Theming.ThemeFamilies.Register` and
selected by name. Search the docs for "custom themes" before writing one.

## Modern controls

Every app references them; they are in the default XAML namespace, no prefix: `KpiPanel`, `ChartView`
(`<ChartView><ChartSeries/></ChartView>`), `Sparkline`, `RadialGauge`, `MeterBar`, `ChipLabel`, `Avatar`,
`SegmentedButton`, `HeatmapCalendar`, `EmptyState`, `Stepper`, `ActivityTimeline`, `ApprovalTrail`, `ActionCard`,
`ActionCardList`, `CommandPalette`, `DropZone`, `QueryBuilder`, `DiffViewer`, `KanbanBoard`, `GanttView`,
`SchedulerView`, `OrgChart`, `MapView`, `MediaPlayerView`, `NavigationShell`, `NavigationBar`, `TabBar`,
`ContentDialog`, `InfoBar`, `Snackbar`, `ToggleSwitch`, `NumericUpDown`, `AutoSuggestBox`, `ColorPicker`,
`RatingControl`, and DataGrid columns (`DataGridViewChipColumn`, `DataGridViewSparklineColumn`, ...).

The layout helpers are attached properties under `xmlns:m="urn:wpf-nt:modern"`:
`m:Layout.Spacing`, `m:Layout.Padding`, `m:Layout.Rows="Auto,*,48"`, `m:Layout.Columns`, `m:Adaptive.*`,
`m:Classes.Names`. Restyle a modern control with a `Color` or `SolidColorBrush` resource keyed by its palette name
(`"ChipLabel.Success"`, `"KpiPanel.Background"`). Look up a control's members with the docs server.

## Fluent markup

Windows can be C# expressions instead of XAML (namespace `System.Windows.Controls.Markup`; the markup template adds
the usings, including `using static System.Windows.Controls.Markup.GridSize`):

```csharp
new Grid()
    .Columns(Auto, Star)
    .Rows(Auto, Auto, Star)
    .Children(
        new TextBlock().Text("Name").Cell(0, 0).CenterVertical(),
        new TextBox().Bind(nameof(Customer.Name)).Cell(0, 1),
        new Button().Text("Save").BindCommand(nameof(CustomerViewModel.Save)).Cell(2, 1).End().Top())
    .DataContext(viewModel);
```

Every property has a setter method, every collection an adder (`.Children(...)`, `.Items(...)`), every event
`.OnClick(b => ...)`. A window that implements `IMarkupView` puts its tree in `Build()`, which `dotnet watch` runs
again after a code change. XAML and markup mix freely.

## Build and run

```sh
dotnet build
dotnet run                                       # the desktop window: Windows, macOS, Linux (X11 or Wayland)
dotnet publish -c Release -r osx-arm64           # a macOS .app; linux-x64, win-x64, ... for others
dotnet publish -c Release -p:PublishAot=true     # NativeAOT
WPFNT_PLATFORM=Headless dotnet run               # no window: for tests, CI and agents
```

- Try performance in Release: a Debug build runs WPF's assertions and draws several times slower.
- The browser head: `dotnet publish MyApp.Browser -c Release`, then serve
  `bin/Release/net10.0/browser-wasm/publish/wwwroot` with any static file server. The SDK writes the page and the
  entry point. No workload is needed; `wasm-tools` adds `-p:RunAOTCompilation=true`. Browsers without JavaScript
  Promise Integration (Safari, Firefox) need the asynchronous calls: `await app.RunAsync(window)`,
  `await dialog.ShowDialogAsync()`, `await MessageBox.ShowAsync(...)`. They work on every platform, so prefer them
  in code that must run in the browser.
- Android: `dotnet build MyApp.Android -t:Run` (the `android` workload, a device or an emulator). iOS:
  `dotnet build MyApp.iOS -r iossimulator-arm64` on a Mac with Xcode and the `ios` workload.
- `WPFNT_PLATFORM` picks the backend (`Windows`, `MacOS`, `X11`, `Wayland`, `Sdl`, `Headless`); without it the
  native backend of the session is used, and headless only when there is no display.

To check a change in the running app, enable MCP (`EnableMcp()` from the template, or `WPF_NT_MCP=1`), then use the
`wpf-nt` server's `apps_launch`, `tree`, `invoke`, `screenshot` and `exceptions`. Apps also run scripts of their own:
`MyApp --script steps.txt --out shots`.

## Common errors

- `NETSDK1004`, or projects that do not load right after creating: restore first (`dotnet restore`), then build.
- `WPFNT1001` (a package references Windows Forms): set `<UseWindowsForms>true</UseWindowsForms>`, which brings
  WinForms-NT, or drop that package.
- `WPFNT1003` (no markup compiler for Visual Studio's MSBuild): build with `dotnet build`, or update the package.
- `WPFNT1010`, `WPFNT1011` (browser head without an entry point): App.xaml needs `x:Class`, or set a
  `StartupObject` that calls `BrowserApplication.RunAsync`.
- `WPF0001`: `ThemeMode` is experimental; suppress it in code that sets the theme.
- A blocking call (`ShowDialog`, `MessageBox.Show`, `Application.Run`) fails in Safari or Firefox: use the `...Async`
  form.
- Android: `Application` or `Window` is ambiguous: the head must `<Using Remove="Android.App" />` and
  `<Using Remove="Android.Widget" />` (the template does).
- A WPF API that needs Win32 (`HwndSource`, `WndProc`, P/Invoke into user32): Linux and macOS apps get a
  compatibility layer for UI calls; search the docs for "compatibility" before working around it.
- The designer shows an old control or none: build the project; the designer loads the project's build output.
