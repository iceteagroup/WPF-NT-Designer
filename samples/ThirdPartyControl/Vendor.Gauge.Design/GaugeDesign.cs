// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Vendor.Design;
using WpfNT.Designer.Extensibility;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Metadata;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Extensibility.PropertyEditing;

[assembly: ProvideMetadata(typeof(GaugeMetadata))]

namespace Vendor.Design;

/// <summary>Attaches the gauge's designers (the runtime assembly knows nothing about them).</summary>
public sealed class GaugeMetadata : IProvideAttributeTable
{
    /// <inheritdoc/>
    public AttributeTable AttributeTable
    {
        get
        {
            var b = new AttributeTableBuilder();
            b.AddCustomAttributes(
                typeof(Gauge),
                new FeatureAttribute(typeof(GaugeInitializer)),
                new FeatureAttribute(typeof(GaugeActions)),
                new FeatureAttribute(typeof(GaugeAdorner)),
                new FeatureAttribute(typeof(GaugeMenu)));
            b.AddCustomAttributes(typeof(Gauge), nameof(Gauge.Value), new PropertyValueEditorAttribute(typeof(GaugeValueEditor)));
            b.AddCustomAttributes(typeof(BrokenPanel), new FeatureAttribute(typeof(BrokenPanelPlacement)));
            return b.CreateTable();
        }
    }
}

/// <summary>A dropped gauge starts half full.</summary>
public sealed class GaugeInitializer : DefaultInitializer
{
    /// <inheritdoc/>
    public override void InitializeDefaults(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.Properties[nameof(Gauge.Value)].SetValue(50.0);
        item.Properties[nameof(Gauge.Maximum)].SetValue(100.0);
    }
}

/// <summary>The gauge's smart tag.</summary>
public sealed class GaugeActions : ActionProvider
{
    /// <inheritdoc/>
    public override IEnumerable<DesignerAction> GetActions(ModelItem item)
    {
        yield return new DesignerActionHeader("Gauge");
        yield return new DesignerActionMethod("Fill", gauge => gauge.Properties[nameof(Gauge.Value)].SetValue(Maximum(gauge))) { Description = "Sets the value to the maximum." };
        yield return new DesignerActionMethod("Empty", gauge => gauge.Properties[nameof(Gauge.Value)].SetValue(0.0));
        yield return new DesignerActionProperty("Value", PropertyIdentifier.Of(nameof(Gauge.Value)));
        yield return new DesignerActionText("Vendor sample designer");
    }

    private static double Maximum(ModelItem gauge) =>
        double.TryParse(gauge.Properties[nameof(Gauge.Maximum)].SourceText, NumberStyles.Float, CultureInfo.InvariantCulture, out double max) ? max : 100;
}

/// <summary>
/// The gauge's context menu entry: Reset needle puts every selected gauge back to its default value (one undo step). It
/// is unavailable while a toolbox item is being placed (the designer's <see cref="Tool"/> context item).
/// </summary>
public sealed class GaugeMenu : ContextMenuProvider
{
    /// <inheritdoc/>
    public override IEnumerable<MenuAction> GetItems(IReadOnlyList<ModelItem> selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        bool anySet = selection.Any(g => g.ItemType == typeof(Gauge) && g.Properties[nameof(Gauge.Value)].IsSet);
        bool placing = selection.Count > 0 && selection[0].Context.Items.GetValue<Tool>().CreationToolboxItemId is not null;
        yield return new MenuAction("Reset needle", Reset) { Enabled = anySet && !placing };
    }

    private static void Reset(ModelItem[] items)
    {
        foreach (ModelItem gauge in items.Where(i => i.ItemType == typeof(Gauge)))
        {
            gauge.Properties[nameof(Gauge.Value)].ClearValue();
        }
    }
}

/// <summary>Edits <see cref="Gauge.Value"/> with a slider.</summary>
public sealed class GaugeValueEditor : PropertyValueEditor
{
    /// <inheritdoc/>
    public override FrameworkElement CreateInlineEditor(PropertyValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = value.Value is double d ? d : 0,
            Width = 160,
            Height = 24,
            IsSnapToTickEnabled = true,
            TickFrequency = 1,
        };

        // Moving the slider writes the value (whole numbers): an editor writes what the user picks through PropertyValue.
        slider.ValueChanged += (_, e) =>
        {
            if (value.Value is not double current || Math.Round(current) != Math.Round(e.NewValue))
            {
                value.Value = Math.Round(e.NewValue);
            }
        };
        return slider;
    }
}

/// <summary>A gold badge with the value below the selected gauge.</summary>
public sealed class GaugeAdorner : AdornerProvider
{
    /// <inheritdoc/>
    protected override void OnActivated(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Adorners.Clear();
        var badge = new Border
        {
            Background = Brushes.Gold,
            Padding = new Thickness(4, 0, 4, 0),
            Child = new TextBlock { Text = $"{item.Properties[nameof(Gauge.Value)].SourceText ?? "0"} %", FontSize = 11 },
        };
        AdornerPanel.SetPlacement(badge, new AdornerPlacement(AdornerAnchor.Start, AdornerAnchor.After, new Vector(0, 4), new Size(48, 16)));
        Adorners.Add(badge);
    }

    /// <inheritdoc/>
    protected override void OnDeactivated() => Adorners.Clear();
}

/// <summary>Always fails: the designer must fall back to the base placement and keep the session alive.</summary>
public sealed class BrokenPanelPlacement : PlacementAdapter
{
    /// <inheritdoc/>
    public override bool IsFreeForm => true;

    /// <inheritdoc/>
    public override void SetPosition(ModelItem panel, PlacementRequest request) =>
        throw new InvalidOperationException("BrokenPanel's designer fails on purpose.");
}
