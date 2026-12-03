// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;

namespace WpfNT.Designer.Hosts;

/// <summary>What the document in front is: a WPF NT designer, another product's Design view, or anything else.</summary>
public enum FrontDocument
{
    WpfNTDesigner,
    OtherDesigner,
    Other,
}

/// <summary>
/// Which WPF NT tool windows step aside, and which come back, when another document comes in front.
/// Another designer in front (WinForms NT's, another Windows Forms or XAML designer) hides the panels that
/// are visible; a WPF NT designer in front again shows the ones hidden that way, and only those. A code or text document
/// changes nothing, as Visual Studio leaves its own Toolbox and Properties. No Visual Studio types: tested anywhere.
/// </summary>
public sealed class ToolWindowFollow
{
    private readonly HashSet<string> steppedAside = new(StringComparer.Ordinal);

    /// <summary>The panels hidden because another designer came in front.</summary>
    public IReadOnlyCollection<string> SteppedAside => steppedAside;

    // The editors of the designers whose windows a physical view name does not tell: another XAML designer (its
    // window, Design and XAML in one, has none) and the WinForms NT designer (a form opened through its project, or
    // restored at start, has none).
    private static readonly HashSet<Guid> DesignerEditors =
    [
        new("f11acc28-31d1-4c80-a34b-f4e09d3d753c"), // another XAML designer's editor factory
        new("cd07c22a-d51f-4064-afdb-10cd01d91020"), // and its code page's
        new("8d42ae58-4628-4780-ac3c-6b7e6de7a92a"), // its DesignerTabEditorFactory
        new("d86d8626-915a-4718-a2bd-a7132b925860"), // the WinForms NT designer
    ];

    /// <summary>
    /// The kind of a front document from whether its view is ours, the frame's physical view name and its editor. Another
    /// designer is a "Design" view, a "Form" view (another Windows Forms designer is the C# or Visual Basic editor's
    /// Form view), or a window of another XAML designer or the WinForms NT designer, known by its editor.
    /// </summary>
    public static FrontDocument Kind(bool ours, string? physicalView, Guid editor = default) =>
        ours ? FrontDocument.WpfNTDesigner
        : string.Equals(physicalView, "Design", StringComparison.OrdinalIgnoreCase)
            || string.Equals(physicalView, "Form", StringComparison.OrdinalIgnoreCase)
            || DesignerEditors.Contains(editor) ? FrontDocument.OtherDesigner
        : FrontDocument.Other;

    /// <summary>
    /// The steps for <paramref name="front"/>: each panel with true to hide it, false to show it again. A panel that
    /// <paramref name="visible"/> says is shown is hidden before another designer; the ones this instance hid come back
    /// before ours. The returned steps are taken as done.
    /// </summary>
    public IReadOnlyList<(string Panel, bool Hide)> Steps(FrontDocument front, IEnumerable<string> panels, Func<string, bool> visible)
    {
        var steps = new List<(string, bool)>();
        foreach (string panel in panels)
        {
            if (front == FrontDocument.OtherDesigner && visible(panel))
            {
                steps.Add((panel, true));
                steppedAside.Add(panel);
            }
            else if (front == FrontDocument.WpfNTDesigner && steppedAside.Remove(panel))
            {
                steps.Add((panel, false));
            }
        }

        return steps;
    }

    /// <summary>A panel the user closed or opened by hand is no longer this instance's to bring back.</summary>
    public void Forget(string panel) => steppedAside.Remove(panel);
}
