# ThirdPartyControl

A control as a vendor ships it, and its designer as a separate design assembly, loaded the way a package is
(docs/EXTENSIBILITY.md):

- `Vendor.Gauge` — the runtime assembly: `Vendor.Gauge` (a bar gauge) and `Vendor.BrokenPanel` (a panel whose designer
  fails on purpose, to show fault isolation); `GaugeRack` and `GaugeTick` show toolbox filters
  (`[ToolboxItemFilter]`: a tick is available only when a rack is selected), and `GaugeNeedle` a type kept out of the
  toolbox (`[ToolboxItem(false)]`). It references only WPF NT; it carries no designer code.
- `Vendor.Gauge.Design` — the design assembly. It references the runtime assembly and `WpfNT.Designer.Extensibility`
  only, and attaches through an attribute table (`[assembly: ProvideMetadata]`):
  - a default initializer (a dropped gauge starts at 50 of 100),
  - smart-tag actions (Fill, Empty, the Value property),
  - a property value editor for `Value` (a slider),
  - an adorner (a value badge below the selected gauge, drawn in the server-rendered glyph layer),
  - a placement adapter for `BrokenPanel` that always throws.
- `Consumer` — a project that uses the gauge from a package-shaped folder (`<package>/lib/net10.0/Vendor.Gauge.dll`
  and `<package>/design/Vendor.Gauge.Design.dll`); `GaugeView.xaml` is the document to open.

`tests/WpfNT.Designer.Server.Tests/ThirdPartyTests.cs` lays out the package folder from the built assemblies,
builds the consumer against it and checks every feature through the protocol.
