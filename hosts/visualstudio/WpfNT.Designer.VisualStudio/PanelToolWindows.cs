// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json.Linq;

namespace WpfNT.Designer.VisualStudio;

/// <summary>
/// A panel of the web client (Phase 9a) as a Visual Studio tool window, attached to the active designer's
/// document: selection and edits stay in sync with it.
/// </summary>
internal abstract class PanelToolWindow : ToolWindowPane
{
    private readonly string panel;
    private readonly DesignerView view;
    // The document shown: its server's port and its id there (ids are per server; Phase 15h).
    private (int Port, int Id)? shown;

    private const string EmptyMessage = "Open a XAML file with the WPF NT Designer (Open With…).";

    protected PanelToolWindow(string caption, string panel)
        : base(null)
    {
        Caption = caption;
        this.panel = panel;
        // The outline's arrows and Delete are its tree's, not Visual Studio's commands.
        view = new DesignerView(treeKeys: panel == "outline");
        // The panel's glyph with the WPF NT diamond, so the window tells itself apart from WinForms NT's and Visual Studio's.
        BitmapImageMoniker = WpfNTImages.ToolWindow(panel);
        Content = view;
        view.ShowMessage(EmptyMessage);
        view.MessageReceived += OnMessage;
    }

    // The property grid's Go To Source and Edit Resource (Phase 16n), and the events tab's handler (openCode; Phase
    // 16q): the active designer opens the code view.
    private void OnMessage(JObject message)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (message["type"]?.Value<string>() is "reveal" or "openCode" && message["path"]?.Type == JTokenType.String)
        {
            ((DesignerPackage)Package)?.ActiveDesigner?.Reveal(message["path"]!.Value<string>()!, DesignerPane.Positive(message["line"]), DesignerPane.Positive(message["column"]));
        }
    }

    protected override void Initialize()
    {
        base.Initialize();
        var package = (DesignerPackage)Package;
        package.ActiveDesignerChanged += Show;
        Show(package.ActiveDesigner);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (Package is DesignerPackage package)
            {
                package.ActiveDesignerChanged -= Show;
            }

            view.Dispose();
        }

        base.Dispose(disposing);
    }

    private void Show(DesignerPane? designer)
    {
        if (designer is null)
        {
            // The active designer closed (also with its solution): its outline and properties go with it.
            shown = null;
            view.ShowMessage(EmptyMessage);
            return;
        }

        if (designer.Server is not { } server || designer.DocumentId is not int id || shown == (server.Port, id))
        {
            return;
        }

        shown = (server.Port, id);
        ((DesignerPackage)Package).JoinableTaskFactory.RunAsync(() => view.LoadAsync(server, new Dictionary<string, string> { ["panel"] = panel, ["document"] = id.ToString(System.Globalization.CultureInfo.InvariantCulture) }))
            .FileAndForget("WpfNT.Designer/ShowPanel");
    }
}

[Guid(PackageIds.PropertiesWindowGuidString)]
internal sealed class PropertiesToolWindow() : PanelToolWindow("WPF NT Properties", "properties");

[Guid(PackageIds.OutlineWindowGuidString)]
internal sealed class OutlineToolWindow() : PanelToolWindow("WPF NT Outline", "outline");

[Guid(PackageIds.ToolboxWindowGuidString)]
internal sealed class ToolboxToolWindow() : PanelToolWindow("WPF NT Toolbox", "toolbox");

[Guid(PackageIds.DataWindowGuidString)]
internal sealed class DataToolWindow() : PanelToolWindow("WPF NT Data", "data");

/// <summary>The Resources panel (Phase 16s; a panel of the resources in scope).</summary>
[Guid(PackageIds.ResourcesWindowGuidString)]
internal sealed class ResourcesToolWindow() : PanelToolWindow("WPF NT Resources", "resources");
