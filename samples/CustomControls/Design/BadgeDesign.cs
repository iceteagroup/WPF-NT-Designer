// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfNT.Designer.Extensibility.Metadata;
using WpfNT.Designer.Extensibility.PropertyEditing;

[assembly: ProvideMetadata(typeof(CustomControls.Design.BadgeMetadata))]

namespace CustomControls.Design;

/// <summary>The designer metadata of the project's controls.</summary>
public sealed class BadgeMetadata : IProvideAttributeTable
{
    /// <inheritdoc/>
    public AttributeTable AttributeTable
    {
        get
        {
            var b = new AttributeTableBuilder();
            b.AddCustomAttributes(typeof(Badge), nameof(Badge.Shape), new PropertyValueEditorAttribute(typeof(BadgeShapeEditor)));
            return b.CreateTable();
        }
    }
}

/// <summary>
/// Edits <see cref="Badge.Shape"/> with a picture of each shape (an extended editor, opened from the row's "…").
/// Layout (design units): one button per shape at 8,8, 80,8 and 152,8, each 64x56; the picture is the shape itself.
/// </summary>
public sealed class BadgeShapeEditor : ExtendedPropertyValueEditor
{
    /// <inheritdoc/>
    public override FrameworkElement CreateInlineEditor(PropertyValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new TextBlock { Text = value.StringValue ?? nameof(BadgeShape.Rounded) };
    }

    /// <inheritdoc/>
    public override FrameworkElement CreateExtendedEditor(PropertyValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string current = value.StringValue ?? nameof(BadgeShape.Rounded);
        var canvas = new Canvas { Width = 224, Height = 72 };
        BadgeShape[] shapes = [BadgeShape.Rounded, BadgeShape.Square, BadgeShape.Pill];
        for (int i = 0; i < shapes.Length; i++)
        {
            BadgeShape shape = shapes[i];
            var picture = new Border
            {
                Width = 44,
                Height = 24,
                Background = new SolidColorBrush(Color.FromRgb(0xDC, 0x14, 0x3C)),
                CornerRadius = shape switch
                {
                    BadgeShape.Square => new CornerRadius(0),
                    BadgeShape.Pill => new CornerRadius(12),
                    _ => new CornerRadius(5),
                },
            };
            var content = new StackPanel();
            content.Children.Add(picture);
            content.Children.Add(new TextBlock { Text = shape.ToString(), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center });
            var button = new Button
            {
                Content = content,
                Width = 64,
                Height = 56,
                ToolTip = shape.ToString(),
                BorderThickness = new Thickness(shape.ToString() == current ? 2 : 1),
            };
            button.Click += (_, _) => value.Value = shape;
            Canvas.SetLeft(button, 8 + (i * 72));
            Canvas.SetTop(button, 8);
            canvas.Children.Add(button);
        }

        return canvas;
    }
}
