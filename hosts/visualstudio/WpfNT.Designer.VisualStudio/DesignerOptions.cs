// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;
using WpfNT.Designer.Hosts;

namespace WpfNT.Designer.VisualStudio;

/// <summary>
/// Tools | Options | WPF NT Designer | General. Visual Studio's Options page shows the same options from registration.json
/// (UnifiedOptions fills this page from it): an option added or changed here is changed there too.
/// </summary>
[Guid(PackageIds.OptionsPageGuidString)]
internal sealed class DesignerOptions : DialogPage
{
    /// <summary>
    /// The MCP endpoint, the setting VS Code calls <c>wpfNT.designer.mcp</c>; on by default. Servers keep the switch
    /// they were started with, so a change reaches the projects whose designers open after it.
    /// </summary>
    [Category("MCP")]
    [DisplayName("Enable MCP endpoint")]
    [Description("Lets Copilot and other agents read and edit the open designers through the designer's own edit operations. The designer server adds its MCP launcher (wpf-nt-designer-mcp) to %USERPROFILE%\\.mcp.json, which Copilot in Visual Studio reads for every solution, and to the user config of the other agents found (Claude Code, Copilot CLI, Cursor, Gemini CLI, Codex). It also installs the wpf-nt agent skill (how to build WPF NT apps) in the user skills folders of Claude Code, Copilot and the other agents found, and, for Claude Code and Copilot, a rule that applies to .xaml files: change them with the designer's tools, not by editing the file. Applies to designer servers started after the change.")]
    [Setting("wpfNTDesigner.general.mcp.enabled")]
    [DefaultValue(true)]
    public bool Mcp { get; set; } = true;

    // Phase 16b: the snapping settings, the same values as the artboard toolbar's buttons and VS Code's
    // wpfNT.designer.snapToGrid, snapToSnapLines, showGrid and gridSize. Each server starts with them, a change here
    // reaches the running servers, and a toolbar button's change comes back here (DesignerPackage.Snapping, hosts/common/SnapMirror.cs).

    [Category("Snapping")]
    [DisplayName("Snap to gridlines")]
    [Description("Moves and resizes on the artboard snap to the grid. Off by default.")]
    [Setting("wpfNTDesigner.general.snapping.snapToGrid")]
    [DefaultValue(false)]
    public bool SnapToGrid { get; set; }

    [Category("Snapping")]
    [DisplayName("Snap to snaplines")]
    [Description("Moves and resizes snap to the edges, margins and text baselines of nearby controls.")]
    [Setting("wpfNTDesigner.general.snapping.snapToSnapLines")]
    [DefaultValue(true)]
    public bool SnapToSnapLines { get; set; } = true;

    [Category("Snapping")]
    [DisplayName("Show snapping grid")]
    [Description("Draws the snapping grid on the artboard.")]
    [Setting("wpfNTDesigner.general.snapping.showGrid")]
    [DefaultValue(false)]
    public bool ShowGrid { get; set; }

    [Category("Snapping")]
    [DisplayName("Grid size")]
    [Description("The grid's spacing in design units, from 2 to 100.")]
    [Setting("wpfNTDesigner.general.snapping.gridSize")]
    [DefaultValue(8.0)]
    public double GridSize { get; set; } = 8;

    /// <summary>Gets the snapping settings as the server takes them.</summary>
    internal SnapSettings Snapping => new SnapSettings(SnapToGrid, SnapToSnapLines, ShowGrid, GridSize).Normalized();

    /// <summary>Raised after the options changed: OK in the older Options dialog, or a change in the Options page.</summary>
    internal event Action? Applied;

    internal void RaiseApplied() => Applied?.Invoke();

    protected override void OnApply(PageApplyEventArgs e)
    {
        // A grid size the server would refuse (not a number from 2 to 100) falls back to the default.
        GridSize = SnapSettings.ValidGridSize(GridSize);
        base.OnApply(e);
        if (e.ApplyBehavior == ApplyKind.Apply)
        {
            Applied?.Invoke();
        }
    }
}
