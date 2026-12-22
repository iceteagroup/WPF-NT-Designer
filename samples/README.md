# samples

Small WPF NT apps and XAML files used by tests and manual checks.

`samples/ThirdPartyControl` is a control vendor's sample: a gauge control, its design assembly and an application that uses it (see its README).

`samples/CustomControls` is the project used by the project-loading tests; its `Design/` folder is a design assembly with a vendor extended editor (`Badge.Shape`, Phase 16d).

`samples/IdeShowcase/IdeShowcase.xaml` is a single loose XAML page drawn like a dark IDE (menu, toolbar, Solution Explorer, code editor tabs, Properties, Error List, status bar), used for screenshots of the designer (`screenshots/ide-showcase/`).

`samples/CustomControls/IdeShowcaseView.xaml` is a data-bound copy of the IDE showcase page with `d:DataContext` set to `CustomControls.Showcase.IdeShowcaseViewModel` (`IdeShowcaseViewModel.cs`), used for the zoom, snapping and data binding screenshots (`screenshots/ide-showcase-1080p/`).

`samples/VbApp` is a Visual Basic WPF NT project (`VbApp.vbproj`): a VB control (`StatusBadge`), a window whose `.xaml.vb` wires one handler by the XAML and others by `Handles`. Its XAML is not markup-compiled, as in `CustomControls`.
