# WPF NT prebuilt for CI

`wpfnt-prebuilt.tgz` is a WPF NT prebuilt folder (`prebuilt/` with `lib/`, `native/`, `optional/`, `pbt/` and
`pbt-net472/`), made by WPF NT's `eng/WPF-NT/make-prebuilt.sh` from iceteagroup/WPF-NT ea092ec. CI unpacks it and sets
`WPFNT_PREBUILT`, so the build references these assemblies instead of the `WpfNt.Prebuilt` package on GitHub Packages
(whose pinned version lacks `PresentationNative_cor3.dll`). The assemblies are managed only and the same on
Linux, macOS and Windows, but the WPF NT ones are built for x64 only, so CI's macOS leg runs on an Intel runner
(`macos-15-intel`): an arm64 runtime cannot load them.

To move CI to another WPF NT commit, run `make-prebuilt.sh <dir>` there, then replace the archive:

```bash
tar czf eng/wpfnt-prebuilt/wpfnt-prebuilt.tgz -C <dir>/.. "$(basename <dir>)"   # one top folder named prebuilt/
```

Locally: `mkdir -p /tmp/pb && tar xzf eng/wpfnt-prebuilt/wpfnt-prebuilt.tgz -C /tmp/pb && export WPFNT_PREBUILT=/tmp/pb/prebuilt`.

`wpfnt-prebuilt-net48.tgz` adds `prebuilt/net48/lib`: WPF NT's .NET Framework 4.8 build (docs/NETFRAMEWORK.md in
WPF NT), for `samples/NetFrameworkControls`, the net48 project the designer's tests open. It comes from
`make-prebuilt.sh` on iceteagroup/WPF-NT 0002436 (the net48 branch of WPF NT PR 5), trimmed to what a control
library compiles against: the themes, Ribbon, WpfNt.Modern, WpfNt.Accessibility, UIAutomationClient,
System.Windows.Presentation and the PresentationFramework-System* extensions are left out. Unpack it into the same
folder as `wpfnt-prebuilt.tgz`:

```bash
tar xzf eng/wpfnt-prebuilt/wpfnt-prebuilt-net48.tgz -C /tmp/pb
```
