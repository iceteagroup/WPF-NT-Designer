// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using WpfNT.Designer.Hosts;

namespace WpfNT.Designer.VisualStudio;

/// <summary>
/// The WPF NT tool windows follow the document in front: with another product's designer in front
/// (another WPF or WinForms designer, WinForms NT's) the visible WPF NT panels step aside, hidden, so that only one
/// product's Toolbox and Properties are on screen; a WPF NT designer in front again shows them where they were.
/// </summary>
internal sealed class FrontDocumentWatcher : IVsSelectionEvents, IDisposable
{
    private static readonly string[] Panels = ["toolbox", "properties", "outline", "data", "resources"];

    private readonly DesignerPackage package;
    private readonly IVsMonitorSelection selection;
    private readonly ToolWindowFollow follow = new();
    private uint cookie;

    public FrontDocumentWatcher(DesignerPackage package, IVsMonitorSelection selection)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        this.package = package;
        this.selection = selection;
        ErrorHandler.ThrowOnFailure(selection.AdviseSelectionEvents(this, out cookie));
    }

    public void Dispose()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (cookie != 0)
        {
            selection.UnadviseSelectionEvents(cookie);
            cookie = 0;
        }
    }

    public int OnElementValueChanged(uint elementid, object varValueOld, object varValueNew)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (elementid == (uint)VSConstants.VSSELELEMID.SEID_DocumentFrame)
        {
            Follow(varValueNew as IVsWindowFrame);
        }

        return VSConstants.S_OK;
    }

    public int OnSelectionChanged(IVsHierarchy pHierOld, uint itemidOld, IVsMultiItemSelect pMISOld, ISelectionContainer pSCOld, IVsHierarchy pHierNew, uint itemidNew, IVsMultiItemSelect pMISNew, ISelectionContainer pSCNew) => VSConstants.S_OK;

    public int OnCmdUIContextChanged(uint dwCmdUICookie, int fActive) => VSConstants.S_OK;

    private void Follow(IVsWindowFrame? front)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        object? view = null;
        object? physical = null;
        Guid editor = Guid.Empty;
        if (front != null)
        {
            front.GetProperty((int)__VSFPROPID.VSFPROPID_DocView, out view);
            front.GetProperty((int)__VSFPROPID.VSFPROPID_pszPhysicalView, out physical);
            front.GetGuidProperty((int)__VSFPROPID.VSFPROPID_guidEditorType, out editor);
        }

        FrontDocument kind = ToolWindowFollow.Kind(view is DesignerPane, physical as string, editor);
        foreach ((string panel, bool hide) in follow.Steps(kind, Panels, Visible))
        {
            try
            {
                if (Frame(panel) is IVsWindowFrame frame)
                {
                    ErrorHandler.ThrowOnFailure(hide ? frame.Hide() : frame.ShowNoActivate());
                }
            }
            catch (Exception e)
            {
                follow.Forget(panel);
                package.Log($"The WPF NT {panel} window could not follow the document in front: {e.Message}");
            }
        }
    }

    private bool Visible(string panel)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return Frame(panel) is IVsWindowFrame frame && frame.IsVisible() == VSConstants.S_OK;
    }

    // The panel's frame when its tool window was created (never creates one).
    private IVsWindowFrame? Frame(string panel)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Type? type = panel switch
        {
            "toolbox" => typeof(ToolboxToolWindow),
            "properties" => typeof(PropertiesToolWindow),
            "outline" => typeof(OutlineToolWindow),
            "data" => typeof(DataToolWindow),
            "resources" => typeof(ResourcesToolWindow),
            _ => null,
        };
        return type is null ? null : package.FindToolWindow(type, 0, false)?.Frame as IVsWindowFrame;
    }
}
