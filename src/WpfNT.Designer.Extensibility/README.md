[![WPF-NT Designer: one designer, every IDE, every OS. Visual Studio, VS Code and Rider.](https://raw.githubusercontent.com/iceteagroup/WPF-NT-Designer/main/docs/images/banner/banner-dark.svg)](https://wpf-nt.org/designer)

# IceTeaGroup.WPF-NT.Designer.Extensibility

The extensibility API of the [WPF-NT Designer](https://github.com/iceteagroup/WPF-NT-Designer), the visual XAML designer of
[WPF-NT](https://wpf-nt.org) for Visual Studio, VS Code and Rider. Reference it from a control's **design assembly** to give
the control metadata, adorners, context menus, initializers, smart tag actions and property editors (namespace
WpfNT.Designer.Extensibility). The built-in designers use the same API.

![The WPF-NT Designer in VS Code: a custom view on the design surface, with its properties, document outline and toolbox](https://raw.githubusercontent.com/iceteagroup/WPF-NT-Designer/main/screenshots/ide-showcase-1080p/01-overview.png)

## Quick start

Reference the package from the design assembly only:

```xml
<PackageReference Include="IceTeaGroup.WPF-NT.Designer.Extensibility" Version="1.*-*" PrivateAssets="all" ExcludeAssets="runtime" />
```

1.\*-\* takes the newest 1.x package, previews included. The package is published under the IceTeaGroup.* prefix on
nuget.org (formerly WPF-NT.Designer.Extensibility).

The package has no dependencies: the design assembly gets WPF-NT from its control's WPF-NT reference, and the designer
loads its own copy of the API, so nothing of it is copied or shipped.

## Registering designers

A design assembly names its metadata providers with an assembly attribute; each returns an attribute table that
attaches feature providers and editors to control types, so the runtime assembly needs no designer attributes:

```csharp
using WpfNT.Designer.Extensibility;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Metadata;
using WpfNT.Designer.Extensibility.Model;

[assembly: ProvideMetadata(typeof(GaugeMetadata))]

public sealed class GaugeMetadata : IProvideAttributeTable
{
    public AttributeTable AttributeTable
    {
        get
        {
            var b = new AttributeTableBuilder();
            b.AddCustomAttributes(typeof(Gauge), new FeatureAttribute(typeof(GaugeInitializer)));
            return b.CreateTable();
        }
    }
}

/// A gauge dropped from the toolbox starts half full.
public sealed class GaugeInitializer : DefaultInitializer
{
    public override void InitializeDefaults(ModelItem item) => item.Properties[nameof(Gauge.Value)].SetValue(50.0);
}
```

## Shipping the design assembly

The designer looks for &lt;Name&gt;.Design.dll next to &lt;Name&gt;.dll, or in the design/ folder of the NuGet package the
assembly comes from. Pack it there, so applications never ship it:

```xml
<None Include="path/to/Vendor.Gauge.Design.dll" Pack="true" PackagePath="design/" />
```

## Versions

The API is version 1 and frozen: every 1.x package keeps the assembly version 1.0.0.0, so a design assembly built
against any 1.x loads in every later 1.x designer.

## More

- The guide: [docs/EXTENSIBILITY.md](https://github.com/iceteagroup/WPF-NT-Designer/blob/main/docs/EXTENSIBILITY.md)
  (XAML namespaces, adorners, context menus, property editors, fault isolation).
- A complete sample: [samples/ThirdPartyControl](https://github.com/iceteagroup/WPF-NT-Designer/tree/main/samples/ThirdPartyControl).
- The other NT designers have packages named alike: IceTeaGroup.WinForms-NT.Designer.Extensibility and IceTeaGroup.MAUI-NT.Designer.Extensibility.

MIT license, Copyright (c) Ice Tea Group LLC.
