# Extending the WPF NT designer

Designers for controls live in **design assemblies**, separate from the runtime control assemblies, and use only the
public API in `WpfNT.Designer.Extensibility`. The built-in designers (`src/WpfNT.Designer.Design`) use exactly the same
API; an architecture test enforces it. `samples/ThirdPartyControl` is a complete example.

The MAUI NT designer's API (`MauiNT.Designer.Extensibility`) has the same shape on MAUI types, and the three NT
designers ship their APIs as packages named alike: `IceTeaGroup.WinForms-NT.Designer.Extensibility`,
`IceTeaGroup.WPF-NT.Designer.Extensibility` and `IceTeaGroup.MAUI-NT.Designer.Extensibility`.

## Version

The API is **version 1, frozen**. Its surface is `src/WpfNT.Designer.Extensibility/PublicAPI.Shipped.txt`; the public
API analyzers fail the build on any public change that is not listed, and `PublicAPI.Unshipped.txt` lists only
additions that design assemblies built against 1.0 survive: no abstract member and no member of a 1.0 interface
(`tests/WpfNT.Designer.Architecture.Tests`, `ThePublicApiIsFrozenAtVersionOne`).

**1.0** includes `ModelProperty.PropertyType` (the property's value type) and `ModelProperty.Value` (the value set in the
source: a property element's `ModelItem`, null for the items of a collection property, or attribute text or the
content property's element text converted to the property type; markup extensions stay text), as the MAUI NT
designer's does.

**1.1** adds `SnapLineProvider`, `SnapLine` and `SnapLineType`: snap lines a control declares itself, and change notifications: `ModelService.ModelChanged`
(`ModelChangedEventArgs`: the items added and removed and the properties changed, once per outermost editing scope,
for the user's edits too), `ModelItem.PropertyChanged` (`ModelItem` implements `INotifyPropertyChanged`), and
`ServiceManager.Subscribe` / `Unsubscribe` (called when a service is published, at once when it already is) with
`ServiceManager.CallbackFailed`. The document is loaded again after each change: a provider subscribes from the
context it is given and finds the new items there.

- The assembly version is `1.0.0.0` for every 1.x release, so a design assembly built against any 1.x loads in every
  later 1.x designer. The package and file versions carry the minor and patch numbers.
- A 1.x release may add members and types (listed in `PublicAPI.Unshipped.txt` until it ships, then moved to
  `PublicAPI.Shipped.txt`); it never removes or changes a shipped one. That would be version 2.

## The package

Reference the API without copying it: the designer loads its own copy, and a design assembly's copy is never used.
The NuGet package `IceTeaGroup.WPF-NT.Designer.Extensibility` (its 1.x version; a prerelease carries a suffix, e.g.
`1.0.0-preview.1`) has no dependencies: the design assembly gets WPF NT from its control's WPF NT reference.

```xml
<PackageReference Include="IceTeaGroup.WPF-NT.Designer.Extensibility" Version="1.*-*" PrivateAssets="all" ExcludeAssets="runtime" />
```

or, without the package, the assembly the designer builds:

```xml
<Reference Include="WpfNT.Designer.Extensibility">
  <HintPath>path/to/WpfNT.Designer.Extensibility.dll</HintPath>
  <Private>false</Private>
</Reference>
```

The `Publish` workflow (`.github/workflows/publish.yml`, run by hand or by a pushed `v<version>` tag) packs it and
pushes it to nuget.org with trusted publishing (see the workflow's header).

## Where the designer finds design assemblies

For every assembly the project references (its copy-local files and its own output), the designer looks for
`<Name>.Design.dll`:

1. next to `<Name>.dll`, or
2. in the `design/` folder of the NuGet package the assembly comes from: for `<package>/lib/<tfm>/<Name>.dll`,
   the file `<package>/design/<Name>.Design.dll`.

Pack a design assembly into the `design/` folder of the control's package, so applications never ship it:

```xml
<None Include="path/to/Vendor.Gauge.Design.dll" Pack="true" PackagePath="design/" />
```

## XAML namespaces of controls

A dropped control of a project or vendor assembly is written with the XAML namespace its assembly maps its CLR
namespace to (`[assembly: XmlnsDefinition("urn:vendor:gauge", "Vendor")]`), with the prefix `[XmlnsPrefix]` suggests,
declared on the root when missing (`xmlns:vg="urn:vendor:gauge"`); an existing declaration of the URI or of the
`clr-namespace` is used first. Without `XmlnsDefinition`, the type is written as `clr-namespace:` (`local`). WPF's
own types take the document's prefix for WPF's namespace when it is not the default (`<wpf:Button>`; Phase 16r).
Markup a designer writes as text does not: write WPF's markup extensions with `ModelService.WpfQualifier` (the empty
string, or the prefix and a colon), as the DataGrid Columns editor does:

```csharp
string w = item.Context.Services.GetService<ModelService>()?.WpfQualifier ?? string.Empty;
column.Properties["Binding"].SetValue($"{{{w}Binding Name}}");   // {Binding Name} or {wpf:Binding Name}
```

Design assemblies are loaded into the surface host process together with the project and reloaded when the
project is rebuilt.

## Registering designers

A design assembly names its metadata providers with an assembly attribute; each returns an attribute table that
attaches feature providers and editors to control types, so the runtime assembly needs no designer attributes:

```csharp
[assembly: ProvideMetadata(typeof(GaugeMetadata))]

public sealed class GaugeMetadata : IProvideAttributeTable
{
    public AttributeTable AttributeTable
    {
        get
        {
            var b = new AttributeTableBuilder();
            b.AddCustomAttributes(typeof(Gauge), new FeatureAttribute(typeof(GaugeActions)), new FeatureAttribute(typeof(GaugeAdorner)));
            b.AddCustomAttributes(typeof(Gauge), nameof(Gauge.Value), new PropertyValueEditorAttribute(typeof(GaugeValueEditor)));
            return b.CreateTable();
        }
    }
}
```

`[Feature]` attributes placed directly on a control type work too. Lookup walks the type hierarchy: providers of
the type itself come first, then those of its base types; at the same type, later tables (project design assemblies)
win over earlier ones (the built-ins).

## The API

| Area | Types | Used for |
| --- | --- | --- |
| Model | `ModelItem`, `ModelProperty`, `ModelItemCollection`, `ModelEditingScope`, `ModelFactory`, `ModelService`, `ViewItem` | Reading and changing the document. Every change is a minimal edit of the XAML text; a scope is one undo step and is reverted when disposed without `Complete()`. `ModelService.ModelChanged` and `ModelItem.PropertyChanged` tell of every change once its outermost scope completes, the user's edits included (1.1). |
| Context | `EditingContext`, `ServiceManager`, `ContextItemManager`, `Selection`, `Tool`, `DesignView` | Document services and state. The designer sets `Selection` on every selection change, `Tool` when a toolbox item is picked and when the pointer is back, and `DesignView` (zoom, visible area, template scope) when one of them changes; `Items.Subscribe<T>` calls back on each change (Phase 16r). `Services.Subscribe<T>` calls back when a service is published, at once when it already is (1.1). A subscriber that throws is reported like any extension failure. The context belongs to one load of the document: after a reload (an edit, a rebuild) providers get a new one, with the tool and view carried over and the selection sent again. |
| Layout | `PlacementAdapter`, `PlacementRequest`, `ParentAdapter` | How a panel positions children after a move, resize or drop; which elements take children and in which order. |
| Visual | `AdornerProvider`, `AdornerPanel`, `AdornerPlacement` | WPF NT elements drawn above the selected element, in the server-rendered glyph layer. |
| Context menu | `ContextMenuProvider`, `MenuAction` | Entries of the surface's and the outline's context menu for a selection (Phase 16r): a title, enabled, a check mark and children (a submenu). Choosing one runs `MenuAction.Execute(ModelItem[])` on the selection in one editing scope (one undo step), reverted when it throws. The providers of the primary selection's type are asked; their entries follow the designer's own under a separator. The built-in Edit Additional Templates submenu is such a provider (its entries name designer commands, `DesignerCommand`). |
| Snap lines | `SnapLineProvider`, `SnapLine`, `SnapLineType` | Lines of a control's own that other elements snap to while dragged or resized, as a WinForms `ControlDesigner.SnapLines` (1.1). The designer already snaps to every element's edges, the standard 8-unit spacing around it, its container's padding and its measured text baseline; a provider adds lines inside the control, such as the left edge of its text past an icon or its padding, offsets from the control's top-left corner. A `Baseline` line replaces the measured baseline, also when the control itself is dragged; the first one declared, most specific provider first, wins. Asked again on every layout. |
| Smart tags | `ActionProvider`, `DesignerActionMethod`, `DesignerActionProperty`, `DesignerActionHeader`, `DesignerActionText` | Entries of the smart-tag panel; a method runs in one editing scope. |
| Defaults | `DefaultInitializer` | Values a control gets when dropped from the toolbox. |
| Property editing | `PropertyValueEditor`, `ExtendedPropertyValueEditor`, `DialogPropertyValueEditor`, `CategoryEditor`, `PropertyValue` | Editors are ordinary WPF NT elements, rendered by the designer and streamed to every IDE. A `CategoryEditor` shows above its category (one element, category order); an `ExtendedPropertyValueEditor`'s extended part opens inline below its row. The sample in `samples/CustomControls/Design` shows both paths. |
| Metadata | `AttributeTable`, `AttributeTableBuilder`, `IProvideAttributeTable`, `ProvideMetadataAttribute`, `FeatureAttribute`, `PropertyValueEditorAttribute`, `CategoryEditorAttribute` | Registration. |

The public surface is tracked in `src/WpfNT.Designer.Extensibility/PublicAPI.*.txt` by the public API analyzers;
changing it is a deliberate, reviewed change.

## Fault isolation

Every call into a design assembly is isolated. When a provider throws, the changes it made are reverted, the next
less specific provider (finally the designer's base behaviour) is used, and the failure is reported to the IDE as a
warning diagnostic (`designer-extension`) with the stack trace. A provider that fails three times is disabled for
the session. A design assembly that cannot be loaded is reported the same way; the document still opens.
