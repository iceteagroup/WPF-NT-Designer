// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CustomControls;

/// <summary>A ribbon: a coloured strip. Its toolbox icon is the embedded <c>CustomControls.Ribbon.Icon.png</c> (Visual Studio's naming convention).</summary>
public class Ribbon : Border
{
    /// <summary>Initializes a new instance of the <see cref="Ribbon"/> class.</summary>
    public Ribbon()
    {
        Height = 24;
        Background = Brushes.DodgerBlue;
        CornerRadius = new CornerRadius(4);
    }
}
