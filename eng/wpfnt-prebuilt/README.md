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
