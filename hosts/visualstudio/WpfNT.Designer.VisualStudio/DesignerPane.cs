// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.TextManager.Interop;
using Newtonsoft.Json.Linq;
using WpfNT.Designer.Hosts;

namespace WpfNT.Designer.VisualStudio;

/// <summary>
/// The designer view of one XAML file. Its document data is the file's text buffer (<see cref="IVsTextLines"/>), so the
/// Running Document Table, dirty state, save and undo stay Visual Studio's; <see cref="BufferSync"/> keeps the server's
/// copy equal once the client opened the document.
/// </summary>
internal sealed class DesignerPane : WindowPane, Microsoft.VisualStudio.OLE.Interop.IOleCommandTarget
{
    /// <summary>
    /// Visual Studio's Layout toolbar and Format menu while the designer is the active document: the surface's commands
    /// of the same names (its context menu's Align, Make Same Size and Order).
    /// </summary>
    private static readonly Dictionary<uint, string> LayoutCommands = new()
    {
        [(uint)VSConstants.VSStd97CmdID.AlignLeft] = "align:left",
        [(uint)VSConstants.VSStd97CmdID.AlignVerticalCenters] = "align:center",
        [(uint)VSConstants.VSStd97CmdID.AlignRight] = "align:right",
        [(uint)VSConstants.VSStd97CmdID.AlignTop] = "align:top",
        [(uint)VSConstants.VSStd97CmdID.AlignHorizontalCenters] = "align:middle",
        [(uint)VSConstants.VSStd97CmdID.AlignBottom] = "align:bottom",
        [(uint)VSConstants.VSStd97CmdID.SizeToControlWidth] = "size:width",
        [(uint)VSConstants.VSStd97CmdID.SizeToControlHeight] = "size:height",
        [(uint)VSConstants.VSStd97CmdID.SizeToControl] = "size:both",
        [(uint)VSConstants.VSStd97CmdID.BringToFront] = "order:front",
        [(uint)VSConstants.VSStd97CmdID.SendToBack] = "order:back",
    };

    private readonly DesignerPackage package;
    private readonly string path;
    private readonly IVsTextLines textLines;
    private readonly DesignerView view = new();
    private BufferSync? sync;

    public DesignerPane(DesignerPackage package, string path, IVsTextLines textLines)
        : base(package)
    {
        this.package = package;
        this.path = path;
        this.textLines = textLines;
        Content = view;
        package.OpenDesigners[System.IO.Path.GetFullPath(path)] = this;
        view.ShowMessage("Starting the designer…");
        view.MessageReceived += OnMessage;
        view.Log = package.Log;
        view.GotFocus += (_, _) =>
        {
            Active();
            RefreshCommands();
        };
        package.JoinableTaskFactory.RunAsync(StartAsync).FileAndForget("WpfNT.Designer/StartDesigner");
    }

    public RunningServer? Server { get; private set; }

    public int? DocumentId { get; private set; }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            sync?.Dispose();
            if (undoBuffer is not null)
            {
                undoBuffer.Changed -= OnBufferChanged;
            }

            snapping?.Dispose();
            package.ErrorList?.Remove(path);
            view.Dispose();
            package.OpenDesigners.TryRemove(System.IO.Path.GetFullPath(path), out _);
            if (package.ActiveDesigner == this)
            {
                package.SetActiveDesigner(null);
            }
        }

        base.Dispose(disposing);
    }

    private async Task StartAsync()
    {
        try
        {
            string? project = await package.ProjectOfAsync(path);
            package.Log($"Opening {path} (project: {project ?? "none"}).");
            Server = await package.Servers.ForProjectAsync(project);
            package.Log($"Designer server on port {Server.Port}; loading the designer page.");
            var query = new Dictionary<string, string> { ["file"] = path };
            if (package.PendingTemplates.TryRemove(System.IO.Path.GetFullPath(path), out string? template))
            {
                // Opened by another designer on one of this file's templates (Phase 15h).
                query["template"] = template;
            }

            await view.LoadAsync(Server, query);
            package.Log("Designer page loading.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Any failure is shown (a missing WebView2 runtime, a server that does not start, ...), never a page stuck
            // on "Starting the designer…" (Phase 15d).
            view.ShowMessage($"The WPF NT designer could not start: {e.Message}");
            package.Log($"Could not start the designer for {path}: {e}");
        }
    }

    /// <summary>Enters one of this document's templates (Phase 15h).</summary>
    internal void EnterTemplate(string key) => view.EnterTemplate(key);

    private void OnMessage(JObject message)
    {
        switch (message["type"]?.Value<string>())
        {
            case "opened" when message["documentId"]?.Value<int>() is int id && sync is null && Server is { } server:
                DocumentId = id;
                RefreshCommands();
                package.JoinableTaskFactory.RunAsync(() => AttachAsync(server, id)).FileAndForget("WpfNT.Designer/Attach");
                break;
            case "command":
                RunCommand(message["name"]?.Value<string>());
                break;
            case "openDesigner" when message["path"]?.Type == JTokenType.String && message["templateKey"]?.Type == JTokenType.String:
                package.OpenDesignerOnTemplate(message["path"]!.Value<string>()!, message["templateKey"]!.Value<string>()!);
                break;
            // openCode (Phase 16q): the code-behind at a new or picked handler, or View Code (F7); the same code view.
            case "reveal" or "openCode" when message["path"]?.Type == JTokenType.String:
                Reveal(message["path"]!.Value<string>()!, Positive(message["line"]), Positive(message["column"]));
                break;
        }
    }

    internal static int? Positive(JToken? token) => token?.Type == JTokenType.Integer && token.Value<int>() > 0 ? token.Value<int>() : null;

    // Phase 9f: the designer page's links to a problem's XAML or to the line of the user's code that threw. The code
    // view of an existing file, with the caret at the 1-based line and column.
    /// <remarks>Also what a panel page's reveal does (the property grid's Go To Source in the Properties tool window; Phase 16n).</remarks>
    internal void Reveal(string file, int? line, int? column)
    {
        if (!System.IO.File.Exists(file))
        {
            return;
        }

        IVsWindowFrame? frame = OpenCode(file);
        frame?.Show();
        IVsTextView? view = frame is null ? null : VsShellUtilities.GetTextView(frame);
        if (view is not null)
        {
            int l = Math.Max(0, (line ?? 1) - 1);
            view.SetCaretPos(l, Math.Max(0, (column ?? 1) - 1));
            view.CenterLines(l, 1);
        }
    }

    // A code view of a file. This document itself opens in the core text editor, which takes the designer's text buffer
    // as its document data, so both stay open side by side; another XAML editor wants document data of its own, and
    // Visual Studio would close the designer to open it (found in Phase 15d). Other files open in their usual editor.
    private IVsWindowFrame? OpenCode(string file)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (string.Equals(System.IO.Path.GetFullPath(file), System.IO.Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
        {
            VsShellUtilities.OpenDocumentWithSpecificEditor(package, path, VSConstants.VsEditorFactoryGuid.TextEditor_guid, VSConstants.LOGVIEWID.Code_guid, out _, out _, out IVsWindowFrame frame);
            return frame;
        }

        VsShellUtilities.OpenDocument(package, file, VSConstants.LOGVIEWID.Code_guid, out _, out _, out IVsWindowFrame other);
        return other;
    }

    /// <summary>
    /// Sets the server's snapping options (Phase 16b; Tools &gt; Options changed them) and returns them as the server has
    /// them now, or null without a connection.
    /// </summary>
    internal async Task<ServerSnapOptions?> SetSnappingAsync(SnapSettings settings)
    {
        if (rpc is not { } connection)
        {
            return null;
        }

        return ParseSnapping(await connection.RequestAsync("designer/options", Newtonsoft.Json.Linq.JObject.Parse(settings.ToJson())).ConfigureAwait(false));
    }

    // designer/options' result, or designer/optionsChanged's options; the grid size is checked like the page's.
    private static ServerSnapOptions? ParseSnapping(Newtonsoft.Json.Linq.JToken? token) =>
        token is Newtonsoft.Json.Linq.JObject o
            ? new ServerSnapOptions(new SnapSettings((bool?)o["snapToGrid"] ?? false, (bool?)o["snapToSnapLines"] ?? true, (bool?)o["showGrid"] ?? false, SnapSettings.ValidGridSize((double?)o["gridSize"] ?? SnapSettings.DefaultGridSize)), (long?)o["version"] ?? 0)
            : null;

    private RpcConnection? rpc;
    private IDisposable? snapping;

    private async Task AttachAsync(RunningServer server, int documentId)
    {
        // This connection keeps the buffer in sync and edits other files' buffers for the server (Phase 16g).
        RpcConnection rpc = await RpcConnection.ConnectAsync(server.Port, server.Token, DesignerView.Theme() != "light", hostEditsFiles: true);
        this.rpc = rpc;
        // The toolbar's snapping buttons change the server's options; Tools > Options follows them, and the other
        // servers take them. The server may have started before the page last changed: it takes the page's
        // values now. The package's mirror sends once per server, however many designers it has.
        rpc.On("designer/optionsChanged", p =>
        {
            if (ParseSnapping(p["options"]) is { } options)
            {
                package.JoinableTaskFactory.RunAsync(() => package.Snapping.NotifiedAsync(server, options)).FileAndForget("WpfNT.Designer/SnappingChanged");
            }
        });
        // The document's problems go to Visual Studio's Error List too; attaching sends the current ones.
        rpc.On("diagnostics/update", p =>
        {
            if (p["documentId"]?.Value<int>() != documentId)
            {
                return;
            }

            package.JoinableTaskFactory.RunAsync(async () =>
            {
                await package.JoinableTaskFactory.SwitchToMainThreadAsync();
                package.ErrorList?.Update(path, p["diagnostics"] as JArray);
            }).FileAndForget("WpfNT.Designer/ErrorList");
        });
        // The caret follows the selection: an open code view of this document moves to the selected element.
        rpc.On("selection/changed", p =>
        {
            if (p["documentId"]?.Value<int>() == documentId && p["primaryId"]?.Type == JTokenType.String)
            {
                package.JoinableTaskFactory.RunAsync(() => RevealElementAsync(rpc, documentId, p["primaryId"]!.Value<string>()!)).FileAndForget("WpfNT.Designer/CaretSync");
            }
        });
        snapping?.Dispose();
        snapping = package.Snapping.Attach(server, SetSnappingAsync);
        package.Snapping.ForgetOnExit(server, server.Process);
        package.JoinableTaskFactory.RunAsync(package.Snapping.ReconcileAsync).FileAndForget("WpfNT.Designer/Snapping");
        await package.JoinableTaskFactory.SwitchToMainThreadAsync();
        ITextBuffer buffer = Adapters().GetDocumentBuffer(textLines) ?? throw new InvalidOperationException("The text buffer is not loaded.");
        sync = new BufferSync(package.JoinableTaskFactory, buffer, rpc, documentId, path, package);
        undoBuffer = buffer;
        buffer.Changed += OnBufferChanged;
        await sync.StartAsync();
        Active();
        await package.ShowPanelsAsync();
    }

    // Moves the caret of this document's open code view to an element's start tag, as a split view
    // does. Only a code view already open moves (none is opened or activated), and a caret inside the element stays.
    private async Task RevealElementAsync(RpcConnection connection, int documentId, string componentId)
    {
        await package.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (!VsShellUtilities.IsDocumentOpen(package, path, VSConstants.LOGVIEWID.Code_guid, out _, out _, out IVsWindowFrame? frame) || frame is null
            || VsShellUtilities.GetTextView(frame) is not { } view)
        {
            return;
        }

        JToken? outline = await connection.RequestAsync("document/outline", new JObject { ["documentId"] = documentId });
        await package.JoinableTaskFactory.SwitchToMainThreadAsync();
        JObject? node = (outline?["nodes"] as JArray)?.OfType<JObject>().FirstOrDefault(n => n["componentId"]?.Value<string>() == componentId);
        int? start = node?["sourceStart"]?.Value<int>();
        ITextBuffer? buffer = Adapters().GetDocumentBuffer(textLines);
        if (start is not int offset || buffer is null || sync is not { InSync: true } || offset > buffer.CurrentSnapshot.Length)
        {
            return;
        }

        int end = Math.Min(buffer.CurrentSnapshot.Length, offset + (node?["sourceLength"]?.Value<int>() ?? 0));
        if (ErrorHandler.Succeeded(view.GetCaretPos(out int caretLine, out int caretColumn)))
        {
            int caret = buffer.CurrentSnapshot.GetLineFromLineNumber(Math.Min(caretLine, buffer.CurrentSnapshot.LineCount - 1)).Start.Position + caretColumn;
            if (caret >= offset && caret <= end)
            {
                return;
            }
        }

        ITextSnapshotLine line = buffer.CurrentSnapshot.GetLineFromPosition(offset);
        view.SetCaretPos(line.LineNumber, offset - line.Start.Position);
        view.CenterLines(line.LineNumber, 1);
    }

    private void Active() => package.SetActiveDesigner(this);

    /// <summary>The document's buffer, watched for <see cref="OnBufferChanged"/>.</summary>
    private ITextBuffer? undoBuffer;

    // An edit, an undo or a redo changes what Undo and Redo can do.
    private void OnBufferChanged(object sender, TextContentChangedEventArgs e) => RefreshCommands();

    /// <summary>
    /// Has Visual Studio ask the pane again which of its commands are enabled (Undo, Redo, the Layout toolbar). Visual
    /// Studio asks when its own window has input; clicks and keys in the page go to WebView2's process, so the
    /// buttons stayed as they were when the document opened (greyed out: the document had not opened in the page yet,
    /// nothing to undo) however long the designer was used. The WinForms designer does the same on each change of its
    /// commands' states.
    /// </summary>
    private void RefreshCommands()
    {
        package.JoinableTaskFactory.RunAsync(async () =>
        {
            await package.JoinableTaskFactory.SwitchToMainThreadAsync();
            (GetService(typeof(SVsUIShell)) as IVsUIShell)?.UpdateCommandUI(0);
        }).FileAndForget("WpfNT.Designer/UpdateCommandUI");
    }

    // Visual Studio's Undo and Redo (the Edit menu, the standard toolbar's buttons) on the document's undo history, as the
    // page's Ctrl+Z and Ctrl+Y do, and the Layout toolbar's and Format menu's commands on the surface. Other commands
    // go to the pane's menu commands.
    int Microsoft.VisualStudio.OLE.Interop.IOleCommandTarget.QueryStatus(ref Guid group, uint count, Microsoft.VisualStudio.OLE.Interop.OLECMD[] commands, IntPtr text)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (group == VSConstants.GUID_VSStandardCommandSet97 && commands.Take((int)count).All(c => DesignerCommand(c.cmdID) is not null))
        {
            ITextUndoHistory? history = UndoHistory();
            for (int i = 0; i < count; i++)
            {
                string name = DesignerCommand(commands[i].cmdID)!;
                bool enabled = name switch
                {
                    "undo" => history?.CanUndo == true,
                    "redo" => history?.CanRedo == true,
                    _ => DocumentId is not null,
                };
                commands[i].cmdf = (uint)(Microsoft.VisualStudio.OLE.Interop.OLECMDF.OLECMDF_SUPPORTED | (enabled ? Microsoft.VisualStudio.OLE.Interop.OLECMDF.OLECMDF_ENABLED : 0));
            }

            return VSConstants.S_OK;
        }

        return GetService(typeof(System.ComponentModel.Design.IMenuCommandService)) is Microsoft.VisualStudio.OLE.Interop.IOleCommandTarget menus
            ? menus.QueryStatus(ref group, count, commands, text)
            : (int)Microsoft.VisualStudio.OLE.Interop.Constants.OLECMDERR_E_UNKNOWNGROUP;
    }

    int Microsoft.VisualStudio.OLE.Interop.IOleCommandTarget.Exec(ref Guid group, uint id, uint options, IntPtr input, IntPtr output)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (group == VSConstants.GUID_VSStandardCommandSet97 && DesignerCommand(id) is string name)
        {
            if (name is "undo" or "redo")
            {
                RunCommand(name);
            }
            else
            {
                view.RunCommand(name);
            }

            return VSConstants.S_OK;
        }

        return GetService(typeof(System.ComponentModel.Design.IMenuCommandService)) is Microsoft.VisualStudio.OLE.Interop.IOleCommandTarget menus
            ? menus.Exec(ref group, id, options, input, output)
            : (int)Microsoft.VisualStudio.OLE.Interop.Constants.OLECMDERR_E_UNKNOWNGROUP;
    }

    /// <summary>The designer's command for a command of Visual Studio's standard set, or null.</summary>
    private static string? DesignerCommand(uint id) => id switch
    {
        (uint)VSConstants.VSStd97CmdID.Undo or (uint)VSConstants.VSStd97CmdID.MultiLevelUndo => "undo",
        (uint)VSConstants.VSStd97CmdID.Redo or (uint)VSConstants.VSStd97CmdID.MultiLevelRedo => "redo",
        _ => LayoutCommands.TryGetValue(id, out string? command) ? command : null,
    };

    private ITextUndoHistory? UndoHistory()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return Adapters().GetDocumentBuffer(textLines) is ITextBuffer buffer && GetService(typeof(SComponentModel)) is IComponentModel componentModel
            ? componentModel.GetService<ITextBufferUndoManagerProvider>().GetTextBufferUndoManager(buffer).TextBufferUndoHistory
            : null;
    }

    // Undo, redo and save pressed in the designer (WebView2 keeps the keys): the buffer's undo history and the RDT save.
    private void RunCommand(string? name)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ITextBuffer? buffer = Adapters().GetDocumentBuffer(textLines);
        if (buffer is null)
        {
            return;
        }

        if (name is "toggleToolbox" or "toggleOutline" or "toggleProperties")
        {
            // The toolbar's panel buttons: the tool window opens or closes.
            Type window = name == "toggleToolbox" ? typeof(ToolboxToolWindow) : name == "toggleOutline" ? typeof(OutlineToolWindow) : typeof(PropertiesToolWindow);
            package.JoinableTaskFactory.RunAsync(() => package.ToggleToolWindowAsync(window)).FileAndForget("WpfNT.Designer/ToggleToolWindow");
            return;
        }

        if (name == "properties")
        {
            // F4 in the designer: the WPF NT Properties tool window, not a second grid in the page.
            package.JoinableTaskFactory.RunAsync(() => package.ShowPropertiesAsync()).FileAndForget("WpfNT.Designer/ShowProperties");
            return;
        }

        if (name == "showSource")
        {
            // The toolbar's XAML button: the code view of the same document.
            OpenCode(path)?.Show();
            return;
        }

        if (name is "undo" or "redo")
        {
            var componentModel = (IComponentModel)GetService(typeof(SComponentModel));
            ITextUndoHistory history = componentModel.GetService<ITextBufferUndoManagerProvider>().GetTextBufferUndoManager(buffer).TextBufferUndoHistory;
            if (name == "undo" && history.CanUndo)
            {
                history.Undo(1);
            }
            else if (name == "redo" && history.CanRedo)
            {
                history.Redo(1);
            }
        }
        else if (name == "save" && GetService(typeof(SVsRunningDocumentTable)) is IVsRunningDocumentTable rdt
            && ErrorHandler.Succeeded(rdt.FindAndLockDocument((uint)_VSRDTFLAGS.RDT_NoLock, path, out _, out _, out IntPtr docData, out uint cookie)))
        {
            if (docData != IntPtr.Zero)
            {
                System.Runtime.InteropServices.Marshal.Release(docData);
            }

            ErrorHandler.ThrowOnFailure(rdt.SaveDocuments((uint)__VSRDTSAVEOPTIONS.RDTSAVEOPT_SaveIfDirty, null, VSConstants.VSITEMID_NIL, cookie));
        }
    }

    private IVsEditorAdaptersFactoryService Adapters() =>
        ((IComponentModel)GetService(typeof(SComponentModel))).GetService<IVsEditorAdaptersFactoryService>();
}
