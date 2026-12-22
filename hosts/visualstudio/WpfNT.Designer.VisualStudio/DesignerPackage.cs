// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Linq;
using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using WpfNT.Designer.Hosts;
using Task = System.Threading.Tasks.Task;

namespace WpfNT.Designer.VisualStudio;

/// <summary>
/// The WPF NT designer in Visual Studio (Phase 12): an editor factory for <c>.xaml</c> files ("Open With…"), the
/// designer servers (one per project), and the Properties, Outline, Toolbox and Data tool windows.
/// </summary>
[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[Guid(PackageIds.PackageGuidString)]
[InstalledProductRegistration("#110", "#112", "1.0.0")]
[ProvideMenuResource("Menus.ctmenu", 1)]
// "Open in WPF NT Designer" is hidden until the package has looked at the selection (Commands.vsct): a .xaml file
// selected in Solution Explorer loads the package in the background, so its query decides whether the command shows.
[ProvideUIContextRule(PackageIds.XamlSelectedContextGuidString, name: "XAML file selected", expression: "Xaml", termNames: new[] { "Xaml" }, termValues: new[] { @"HierSingleSelectionName:\.xaml$" })]
[ProvideAutoLoad(PackageIds.XamlSelectedContextGuidString, PackageAutoLoadFlags.BackgroundLoad)]
[ProvideOptionPage(typeof(DesignerOptions), "WPF NT Designer", "General", 0, 0, true, IsInUnifiedSettings = true)]
[ProvideSettingsManifest]
[ProvideEditorFactory(typeof(DesignerEditorFactory), 110, TrustLevel = __VSEDITORTRUSTLEVEL.ETL_AlwaysTrusted)]
[ProvideEditorExtension(typeof(DesignerEditorFactory), ".xaml", 0x10, NameResourceID = 110)]
[ProvideEditorLogicalView(typeof(DesignerEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
[ProvideToolWindow(typeof(PropertiesToolWindow), Style = VsDockStyle.Tabbed, Window = EnvDTE.Constants.vsWindowKindProperties)]
[ProvideToolWindow(typeof(OutlineToolWindow), Style = VsDockStyle.Tabbed, Window = EnvDTE.Constants.vsWindowKindSolutionExplorer)]
[ProvideToolWindow(typeof(ToolboxToolWindow), Style = VsDockStyle.Tabbed, Window = EnvDTE.Constants.vsWindowKindToolbox)]
[ProvideToolWindow(typeof(DataToolWindow), Style = VsDockStyle.Tabbed, Window = EnvDTE.Constants.vsWindowKindToolbox)]
[ProvideToolWindow(typeof(ResourcesToolWindow), Style = VsDockStyle.Tabbed, Window = EnvDTE.Constants.vsWindowKindToolbox)]
public sealed class DesignerPackage : AsyncPackage
{
    private static readonly Guid OutputPaneGuid = new("4f6a1f2e-6b0e-4d8b-9a55-2a3a0f1c7e07");
    private IVsOutputWindowPane? output;
    private ServerManager? servers;
    private UnifiedOptions? unifiedOptions;
    private bool panelsShown;
    private FrontDocumentWatcher? front;

    /// <summary>Raised on the UI thread when the active designer changes.</summary>
    internal event Action<DesignerPane?>? ActiveDesignerChanged;

    internal DesignerPane? ActiveDesigner { get; private set; }

    internal ServerManager Servers => servers ?? throw new InvalidOperationException("The package is not initialized.");

    /// <summary>Writes a line to the "WPF NT Designer" output pane.</summary>
    internal void Log(string line)
    {
        output?.OutputStringThreadSafe(line + Environment.NewLine);

        // Also in Visual Studio's activity log (devenv /log), where start-up problems are looked for.
        ActivityLog.TryLogInformation("WPF NT Designer", line);
    }

    internal void SetActiveDesigner(DesignerPane? designer)
    {
        if (ActiveDesigner == designer)
        {
            return;
        }

        ActiveDesigner = designer;
        ActiveDesignerChanged?.Invoke(designer);
    }

    /// <summary>The project file that contains a file, or null (a file outside any project).</summary>
    internal async Task<string?> ProjectOfAsync(string path)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync();
        var dte = (EnvDTE.DTE?)await GetServiceAsync(typeof(EnvDTE.DTE));
        string? project = dte?.Solution?.FindProjectItem(path)?.ContainingProject?.FullName;
        return string.IsNullOrEmpty(project) ? null : project;
    }

    /// <summary>Shows the panel tool windows the first time a designer opens.</summary>
    internal async Task ShowPanelsAsync()
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync();
        if (panelsShown)
        {
            return;
        }

        panelsShown = true;
        await ShowToolWindowAsync(typeof(PropertiesToolWindow), 0, create: true, DisposalToken);
        await ShowToolWindowAsync(typeof(OutlineToolWindow), 0, create: true, DisposalToken);
        await ShowToolWindowAsync(typeof(ToolboxToolWindow), 0, create: true, DisposalToken);
    }

    /// <summary>Shows and activates the WPF NT Properties tool window (F4 in the designer).</summary>
    /// <summary>
    /// The designer toolbar's toolbox, outline and properties buttons: the tool window is hidden when it is on screen, and
    /// shown otherwise.
    /// </summary>
    internal async Task ToggleToolWindowAsync(Type type)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync();
        if (FindToolWindow(type, 0, false)?.Frame is IVsWindowFrame frame
            && ErrorHandler.Succeeded(frame.IsOnScreen(out int onScreen)) && onScreen != 0)
        {
            frame.Hide();
            return;
        }

        await ShowToolWindowAsync(type, 0, create: true, DisposalToken);
    }

    internal async Task ShowPropertiesAsync()
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync();
        await ShowToolWindowAsync(typeof(PropertiesToolWindow), 0, create: true, DisposalToken);
    }

    protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (await GetServiceAsync(typeof(SVsOutputWindow)) is IVsOutputWindow window)
        {
            Guid pane = OutputPaneGuid;
            window.CreatePane(ref pane, "WPF NT Designer", fInitVisible: 1, fClearWithSolution: 0);
            window.GetPane(ref pane, out output);
        }

        var options = (DesignerOptions)GetDialogPage(typeof(DesignerOptions));
        AttachSettings(options);
        servers = new ServerManager(line => output?.OutputStringThreadSafe(line + Environment.NewLine), () => options.Mcp, () => options.Snapping);
        Snapping = new SnapMirror(() => options.Snapping, settings => WriteSnappingAsync(options, settings), line => output?.OutputStringThreadSafe(line + Environment.NewLine));
        options.Applied += () => JoinableTaskFactory.RunAsync(Snapping.ReconcileAsync).FileAndForget("WpfNT.Designer/Snapping");
        RegisterEditorFactory(new DesignerEditorFactory(this));
        ErrorList = new ErrorListSync(this, (file, line, column) => (ActiveDesigner ?? OpenDesigners.Values.FirstOrDefault())?.Reveal(file, line, column));
        // The panels step aside while another product's designer is in front.
        if (await GetServiceAsync(typeof(SVsShellMonitorSelection)) is IVsMonitorSelection monitor)
        {
            try
            {
                front = new FrontDocumentWatcher(this, monitor);
            }
            catch (Exception e)
            {
                Log($"The tool windows will not follow the document in front: {e.Message}");
            }
        }

        if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)
        {
            AddShow(commands, PackageIds.ShowProperties, typeof(PropertiesToolWindow));
            AddShow(commands, PackageIds.ShowOutline, typeof(OutlineToolWindow));
            AddShow(commands, PackageIds.ShowToolbox, typeof(ToolboxToolWindow));
            AddShow(commands, PackageIds.ShowData, typeof(DataToolWindow));
            AddShow(commands, PackageIds.ShowResources, typeof(ResourcesToolWindow));
            commands.AddCommand(new MenuCommand((_, _) => CopyMcpConfiguration(), new CommandID(PackageIds.CommandSet, PackageIds.CopyMcpConfiguration)));
            var open = new OleMenuCommand((_, e) => OpenInDesigner((e as OleMenuCmdEventArgs)?.InValue as string), new CommandID(PackageIds.CommandSet, PackageIds.OpenInDesigner))
            {
                ParametersDescription = "$", // takes a path from the Command Window and automation
            };

            // Only on XAML files in Solution Explorer: beside WinForms NT's command on a form it was a second
            // "Open in … Designer" that could not open the file. The Command Window keeps it, and the Tools menu has its
            // own command, since this query cannot tell which placement asks.
            open.BeforeQueryStatus += (_, _) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                open.Visible = XamlFiles.OffersOpenIn(SelectedItemPaths());
            };
            commands.AddCommand(open);
            commands.AddCommand(new MenuCommand((_, _) => OpenInDesigner(null), new CommandID(PackageIds.CommandSet, PackageIds.OpenInDesignerFromTools)));
        }
    }

    /// <summary>
    /// Keeps Tools &gt; Options' snapping settings and the open designers' servers in step (Phase 16b): OK in Tools
    /// &gt; Options sends them to the servers, and a toolbar button's change comes back here and goes to the other
    /// servers.
    /// </summary>
    internal SnapMirror Snapping { get; private set; } = null!;

    // A server's toolbar changed the snapping options: Tools > Options mirrors them, so servers started later get them too.
    private async Task WriteSnappingAsync(DesignerOptions options, SnapSettings settings)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync();
        options.SnapToGrid = settings.SnapToGrid;
        options.SnapToSnapLines = settings.SnapToSnapLines;
        options.ShowGrid = settings.ShowGrid;
        options.GridSize = settings.GridSize;
        if (unifiedOptions is null)
        {
            options.SaveSettingsToStorage();
        }
        else
        {
            unifiedOptions.Save();
        }
    }

    // The options in Visual Studio 2026's Options page (registration.json); where it is not there, the older dialog's stay.
    private void AttachSettings(DesignerOptions options)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            unifiedOptions = UnifiedOptions.Attach(this, options, options.RaiseApplied, Log);
        }
        catch (Exception e)
        {
            Log($"The options stay those of the older Options dialog: {e.Message}");
        }
    }

    /// <summary>The designers' problems in Visual Studio's Error List.</summary>
    internal ErrorListSync? ErrorList { get; private set; }

    /// <summary>Templates to enter when a file's designer opens (Phase 15h): full path to template key.</summary>
    internal System.Collections.Concurrent.ConcurrentDictionary<string, string> PendingTemplates { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The open designers by full path, so another designer can send one a template to enter (Phase 15h).</summary>
    internal System.Collections.Concurrent.ConcurrentDictionary<string, DesignerPane> OpenDesigners { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Opens the designer of a file on one of its templates (Phase 15h): Edit Current found the control's template in
    /// App.xaml or a resource dictionary, and Visual Studio edits it in that file.
    /// </summary>
    internal void OpenDesignerOnTemplate(string file, string templateKey)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!System.IO.File.Exists(file))
        {
            return;
        }

        string path = System.IO.Path.GetFullPath(file);
        bool open = OpenDesigners.TryGetValue(path, out DesignerPane? pane);
        if (!open)
        {
            PendingTemplates[path] = templateKey;
        }

        VsShellUtilities.OpenDocumentWithSpecificEditor(this, path, new Guid(PackageIds.EditorFactoryGuidString), VSConstants.LOGVIEWID_Primary, out _, out _, out IVsWindowFrame frame);
        frame?.Show();
        // Its designer was open already: enter the template there.
        pane?.EnterTemplate(templateKey);
    }

    // Phase 15d: "Open in WPF NT Designer" on a .xaml file in Solution Explorer, on the Tools menu for the active
    // document, or with a path from the Command Window and automation (Tools.OpenInWpfNtDesigner C:\path\View.xaml).
    private void OpenInDesigner(string? argument)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string? path = TargetXaml(argument);
        if (path is null)
        {
            VsShellUtilities.ShowMessageBox(this, "Select a .xaml file, or give its path.", "WPF NT Designer", OLEMSGICON.OLEMSGICON_INFO, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
            return;
        }

        VsShellUtilities.OpenDocumentWithSpecificEditor(this, path, new Guid(PackageIds.EditorFactoryGuidString), VSConstants.LOGVIEWID_Primary, out _, out _, out IVsWindowFrame frame);
        frame?.Show();
    }

    // The .xaml file the command applies to: the argument, the item selected in Solution Explorer, or the active document.
    private string? TargetXaml(string? argument)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        static string? Xaml(string? p) => !string.IsNullOrWhiteSpace(p) && p!.Trim().Trim('"').EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ? System.IO.Path.GetFullPath(p.Trim().Trim('"')) : null;
        if (Xaml(argument) is { } given)
        {
            return given;
        }

        var dte = GetService(typeof(EnvDTE.DTE)) as EnvDTE.DTE;
        if (dte?.SelectedItems is { Count: 1 } selected && selected.Item(1)?.ProjectItem is { } item && Xaml(item.FileNames[1]) is { } chosen)
        {
            return chosen;
        }

        return Xaml(dte?.ActiveDocument?.FullName);
    }

    // Phase 14: Visual Studio's Copilot reads MCP servers from .mcp.json files and has no registration API for
    // extensions, so the user pastes this snippet there (or into any other MCP client).
    private void CopyMcpConfiguration()
    {
        RunningServer? server = servers?.WithMcp(ActiveDesigner?.Server?.Project);
        string message;
        if (server is null)
        {
            message = ((DesignerOptions)GetDialogPage(typeof(DesignerOptions))).Mcp
                ? "No designer server with the MCP endpoint is running. Open a XAML file in the WPF NT designer first."
                : "The MCP endpoint is off. Turn it on in Tools > Options > WPF NT Designer, then open a XAML file in the designer.";
        }
        else
        {
            System.Windows.Clipboard.SetText(ServerLauncher.McpConfiguration(server.Port, server.Token));
            message = $"Copied the MCP configuration (http://127.0.0.1:{server.Port}/mcp). Paste it into .mcp.json or your MCP client; the token changes when the server restarts.";
        }

        VsShellUtilities.ShowMessageBox(this, message, "WPF NT Designer", OLEMSGICON.OLEMSGICON_INFO, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            servers?.Dispose();
            unifiedOptions?.Dispose();
            ErrorList?.Dispose();
            ThreadHelper.JoinableTaskFactory.Run(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                front?.Dispose();
            });
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// The paths of the items selected in a hierarchy (Solution Explorer), or null when the selection is not a hierarchy
    /// item (the command comes from the Tools menu or the Command Window).
    /// </summary>
    private System.Collections.Generic.IReadOnlyList<string>? SelectedItemPaths()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (GetService(typeof(SVsShellMonitorSelection)) is not IVsMonitorSelection monitor)
        {
            return null;
        }

        IntPtr hierarchyPointer = IntPtr.Zero, containerPointer = IntPtr.Zero;
        try
        {
            if (ErrorHandler.Failed(monitor.GetCurrentSelection(out hierarchyPointer, out uint item, out IVsMultiItemSelect? multi, out containerPointer)))
            {
                return null;
            }

            var paths = new System.Collections.Generic.List<string>();
            if (multi != null)
            {
                ErrorHandler.ThrowOnFailure(multi.GetSelectionInfo(out uint count, out _));
                var items = new VSITEMSELECTION[count];
                ErrorHandler.ThrowOnFailure(multi.GetSelectedItems(0, count, items));
                foreach (VSITEMSELECTION selected in items)
                {
                    if (selected.pHier is IVsHierarchy owner && ErrorHandler.Succeeded(owner.GetCanonicalName(selected.itemid, out string name)) && !string.IsNullOrEmpty(name))
                    {
                        paths.Add(name);
                    }
                }

                return paths;
            }

            if (hierarchyPointer == IntPtr.Zero || item == VSConstants.VSITEMID_NIL)
            {
                return null;
            }

            if (Marshal.GetObjectForIUnknown(hierarchyPointer) is IVsHierarchy hierarchy && ErrorHandler.Succeeded(hierarchy.GetCanonicalName(item, out string path)) && !string.IsNullOrEmpty(path))
            {
                paths.Add(path);
            }

            return paths;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (hierarchyPointer != IntPtr.Zero)
            {
                Marshal.Release(hierarchyPointer);
            }

            if (containerPointer != IntPtr.Zero)
            {
                Marshal.Release(containerPointer);
            }
        }
    }

    private void AddShow(OleMenuCommandService commands, int id, Type window) =>
        commands.AddCommand(new MenuCommand(
            (_, _) => JoinableTaskFactory.RunAsync(() => ShowToolWindowAsync(window, 0, create: true, DisposalToken)).FileAndForget("WpfNT.Designer/ShowToolWindow"),
            new CommandID(PackageIds.CommandSet, id)));
}
