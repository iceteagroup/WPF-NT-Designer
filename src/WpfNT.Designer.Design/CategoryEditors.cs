// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Extensibility.PropertyEditing;

namespace WpfNT.Designer.Design;

/// <summary>
/// The Text category's font block (Phase 16d), as in Visual Studio's Properties window: the font family and size, and
/// Bold and Italic toggles for the weight and style. A box writes its value on Enter or when the focus leaves it; each
/// change is one undo step. Layout (design units): family box 8,8 180x24; size box 196,8 64x24; Bold 8,40 32x24;
/// Italic 48,40 32x24; the block is 268x72.
/// </summary>
public class TextCategoryEditor : CategoryEditor
{
    private static readonly string[] Consumed = ["FontFamily", "FontSize", "FontWeight", "FontStyle"];

    /// <inheritdoc/>
    public override string TargetCategory => "Text";

    /// <inheritdoc/>
    public override bool ConsumesProperty(PropertyIdentifier property) => property.DeclaringType is null && Consumed.Contains(property.Name);

    /// <inheritdoc/>
    public override FrameworkElement CreateEditor(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var canvas = new Canvas { Width = 268, Height = 72 };
        CategoryEditorParts.Place(canvas, CategoryEditorParts.Box(item, "FontFamily", 180, "Font family"), 8, 8);
        CategoryEditorParts.Place(canvas, CategoryEditorParts.Box(item, "FontSize", 64, "Font size"), 196, 8);
        CategoryEditorParts.Place(canvas, CategoryEditorParts.Toggle(item, "FontWeight", "Bold", "B", "Bold", FontWeights.Bold, FontStyles.Normal), 8, 40);
        CategoryEditorParts.Place(canvas, CategoryEditorParts.Toggle(item, "FontStyle", "Italic", "I", "Italic", FontWeights.Normal, FontStyles.Italic), 48, 40);
        return canvas;
    }
}

/// <summary>
/// The Layout category's block (Phase 16d): width and height, margin and padding, and the horizontal and vertical
/// alignments as buttons. A box writes its value on Enter or when the focus leaves it; a button writes its alignment;
/// each change is one undo step. Layout (design units): Width box 64,8 64x24; Height box 184,8 64x24; Margin box
/// 64,40 184x24; Padding box 64,72 184x24 (disabled when the element has no Padding); horizontal Left, Center, Right,
/// Stretch at 64,104, 110,104, 156,104, 202,104; vertical Top, Center, Bottom, Stretch at the same x, y 136 (each 44x24);
/// the block is 256x168.
/// </summary>
public class LayoutCategoryEditor : CategoryEditor
{
    private static readonly string[] Consumed = ["Width", "Height", "Margin", "Padding", "HorizontalAlignment", "VerticalAlignment"];

    /// <inheritdoc/>
    public override string TargetCategory => "Layout";

    /// <inheritdoc/>
    public override bool ConsumesProperty(PropertyIdentifier property) => property.DeclaringType is null && Consumed.Contains(property.Name);

    /// <inheritdoc/>
    public override FrameworkElement CreateEditor(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var canvas = new Canvas { Width = 256, Height = 168 };
        CategoryEditorParts.Place(canvas, CategoryEditorParts.Label("Width"), 8, 12);
        CategoryEditorParts.Place(canvas, CategoryEditorParts.Box(item, "Width", 64, "Width"), 64, 8);
        CategoryEditorParts.Place(canvas, CategoryEditorParts.Label("Height"), 136, 12);
        CategoryEditorParts.Place(canvas, CategoryEditorParts.Box(item, "Height", 64, "Height"), 184, 8);
        CategoryEditorParts.Place(canvas, CategoryEditorParts.Label("Margin"), 8, 44);
        CategoryEditorParts.Place(canvas, CategoryEditorParts.Box(item, "Margin", 184, "Margin (left, top, right, bottom)"), 64, 40);
        CategoryEditorParts.Place(canvas, CategoryEditorParts.Label("Padding"), 8, 76);
        TextBox padding = CategoryEditorParts.Box(item, "Padding", 184, "Padding (left, top, right, bottom)");
        padding.IsEnabled = item.ItemType.GetProperty("Padding") is not null;
        CategoryEditorParts.Place(canvas, padding, 64, 72);
        CategoryEditorParts.Place(canvas, CategoryEditorParts.Label("Horizontal"), 8, 108);
        CategoryEditorParts.Place(canvas, CategoryEditorParts.Label("Vertical"), 8, 140);
        string[] horizontal = ["Left", "Center", "Right", "Stretch"];
        string[] vertical = ["Top", "Center", "Bottom", "Stretch"];
        for (int i = 0; i < 4; i++)
        {
            CategoryEditorParts.Place(canvas, CategoryEditorParts.Choice(item, "HorizontalAlignment", horizontal[i]), 64 + (i * 46), 104);
            CategoryEditorParts.Place(canvas, CategoryEditorParts.Choice(item, "VerticalAlignment", vertical[i]), 64 + (i * 46), 136);
        }

        return canvas;
    }
}

/// <summary>The parts the built-in category editors are made of.</summary>
internal static class CategoryEditorParts
{
    public static void Place(Canvas canvas, UIElement element, double left, double top)
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        canvas.Children.Add(element);
    }

    public static TextBlock Label(string text) => new() { Text = text, FontSize = 11 };

    /// <summary>A box showing a property's value (the source text, else the effective value); Enter or leaving it writes what was typed.</summary>
    public static TextBox Box(ModelItem item, string name, double width, string tip)
    {
        ModelProperty property = item.Properties[name];
        string shown = property.SourceText ?? Text(item, name, property.ComputedValue);
        var box = new TextBox { Text = shown, Width = width, Height = 24, ToolTip = tip };
        void Commit()
        {
            string text = box.Text.Trim();
            if (text == shown || !Valid(item, name, text))
            {
                return;
            }

            shown = text;
            if (text.Length == 0)
            {
                property.ClearValue();
            }
            else
            {
                property.SetValue(text);
            }
        }

        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Commit();
                e.Handled = true;
            }
        };
        box.LostFocus += (_, _) => Commit();
        return box;
    }

    /// <summary>A toggle for a two-state value (Bold, Italic): on writes the value, off removes it.</summary>
    public static Button Toggle(ModelItem item, string name, string value, string glyph, string tip, FontWeight weight, FontStyle style)
    {
        ModelProperty property = item.Properties[name];
        bool on = string.Equals(property.SourceText ?? Text(item, name, property.ComputedValue), value, StringComparison.OrdinalIgnoreCase);
        var button = new Button
        {
            Content = glyph,
            Width = 32,
            Height = 24,
            FontWeight = weight,
            FontStyle = style,
            ToolTip = tip,
            BorderThickness = new Thickness(on ? 2 : 1),
        };
        Mark(button, on);
        button.Click += (_, _) =>
        {
            if (on)
            {
                property.ClearValue();
            }
            else
            {
                property.SetValue(value);
            }
        };
        return button;
    }

    /// <summary>A button that writes one value of an enumeration (an alignment); the current one is marked.</summary>
    public static Button Choice(ModelItem item, string name, string value)
    {
        ModelProperty property = item.Properties[name];
        bool current = string.Equals(property.SourceText ?? Text(item, name, property.ComputedValue), value, StringComparison.OrdinalIgnoreCase);
        var button = new Button
        {
            Content = value,
            Width = 44,
            Height = 24,
            FontSize = 10,
            ToolTip = $"{name}: {value}",
            BorderThickness = new Thickness(current ? 2 : 1),
        };
        Mark(button, current);
        button.Click += (_, _) => property.SetValue(value);
        return button;
    }

    // The set toggle or current alignment is drawn in the selection colours of the editor's theme (the designer
    // redefines the system colours for its editors), so it reads in light, dark and high contrast themes alike.
    private static void Mark(Button button, bool marked)
    {
        if (marked)
        {
            button.SetResourceReference(Control.BackgroundProperty, SystemColors.HighlightBrushKey);
            button.SetResourceReference(Control.ForegroundProperty, SystemColors.HighlightTextBrushKey);
        }
    }

    // The effective value as the property's converter writes it (Width's NaN is "Auto").
    private static string Text(ModelItem item, string name, object? value)
    {
        if (value is null)
        {
            return string.Empty;
        }

        try
        {
            if (TypeDescriptor.GetProperties(item.ItemType)[name]?.Converter is { } converter && converter.CanConvertTo(typeof(string)))
            {
                return converter.ConvertToInvariantString(value) ?? string.Empty;
            }
        }
        catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidOperationException)
        {
            // the plain text below
        }

        return value is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : value.ToString() ?? string.Empty;
    }

    // Text the property's type cannot convert is not written (the box keeps it, so it can be corrected).
    private static bool Valid(ModelItem item, string name, string text)
    {
        if (text.Length == 0 || text.StartsWith('{'))
        {
            return true;
        }

        try
        {
            TypeConverter? converter = TypeDescriptor.GetProperties(item.ItemType)[name]?.Converter;
            _ = converter?.ConvertFromInvariantString(text);
            return true;
        }
        catch (Exception e) when (e is FormatException or NotSupportedException or ArgumentException or InvalidOperationException or OverflowException)
        {
            return false;
        }
    }
}
