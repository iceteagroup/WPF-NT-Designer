# Third-party notices

This project may include or be derived from third-party code. Each entry lists
the component, its origin, its license, and where it is used in this repository.
Code copied from another project must be listed here before it is merged.

## Copied or ported code

| Component | Origin | License | Used in |
| --- | --- | --- | --- |
| 18 XAML files (test corpus) | iceteagroup/WPF-NT (`samples/`, `tests/WpfNt/`), same copyright owner | MIT | `tests/WpfNT.Designer.Serialization.Tests/Corpus/wpf-nt/` (unchanged copies) |

## Referenced packages (not copied)

| Package | Origin | License | Used in |
| --- | --- | --- | --- |
| IceTeaGroup.WPF-NT (NuGet package) | iceteagroup/WPF-NT: WPF NT, based on dotnet/wpf, with the system.drawing.managed engine compiled in; also carries the Microsoft packages WPF depends on (System.IO.Packaging, System.Private.Windows.Core, System.Windows.Extensions, …) | MIT (WPF NT and dotnet/wpf, dotnet/runtime, dotnet/winforms); system.drawing.managed: private, to be released under MIT (see `docs/DISCOVERY.md`) | `src/` projects with `UsesWpfNt`, tests; not shipped (the designer loads the project's) |
| xunit, xunit.runner.visualstudio | xunit/xunit | Apache-2.0 | tests |
| Microsoft.NET.Test.Sdk | microsoft/vstest | MIT | tests |
| Microsoft.AspNetCore.App (shared framework) | dotnet/aspnetcore | MIT | `WpfNT.Designer.Server` (Kestrel) |
| K4os.Compression.LZ4 | MiloszKrajewski/K4os.Compression.LZ4 | MIT | `WpfNT.Designer.Server` (frame compression) |
| Microsoft.Build, Microsoft.Build.Framework (compile only) | dotnet/msbuild | MIT | `WpfNT.Designer.ProjectSystem` (the SDK's MSBuild is used at run time) |
| Microsoft.Build.Locator | microsoft/MSBuildLocator | MIT | `WpfNT.Designer.ProjectSystem` |
| Microsoft.CodeAnalysis.CSharp | dotnet/roslyn | MIT | `WpfNT.Designer.Server` (event handler stubs in code-behind) |
| Microsoft.CodeAnalysis.VisualBasic | dotnet/roslyn | MIT | `WpfNT.Designer.Server` (event handler stubs in Visual Basic code-behind) |
| Microsoft.CodeAnalysis.PublicApiAnalyzers | dotnet/roslyn-analyzers | MIT | `WpfNT.Designer.Extensibility` (build only, public API tracking) |
| pngjs | pngjs/pngjs | MIT | `shared/` (dev, end-to-end screenshot comparison) |
| @types/pngjs | DefinitelyTyped | MIT | `shared/` (dev) |
| typescript | microsoft/TypeScript | Apache-2.0 | `shared/` (dev) |
| esbuild | evanw/esbuild | MIT | `shared/` (dev, bundles the web client) |
| vitest | vitest-dev/vitest | MIT | `shared/` (dev) |
| @playwright/test | microsoft/playwright | Apache-2.0 | `shared/` (dev) |
| @types/node | DefinitelyTyped | MIT | `shared/` (dev) |

## Notes

- icsharpcode/WpfDesigner may be used as a design reference. Its license must
  be checked and recorded here before any of its code is copied.
- Referenced NuGet packages are covered by their own licenses; keep the table above
  in sync with `Directory.Packages.props`.

## JetBrains/resharper-rider-plugin (Apache-2.0)

`hosts/rider/settings.gradle.kts`, `hosts/rider/build.gradle.kts` and `hosts/rider/protocol/build.gradle.kts` follow
the layout of the build scripts of the ReSharper/Rider plugin template, https://github.com/JetBrains/resharper-rider-plugin
(Copyright JetBrains s.r.o., Apache License 2.0, https://www.apache.org/licenses/LICENSE-2.0). They were rewritten
for this plugin; no other files were copied.
