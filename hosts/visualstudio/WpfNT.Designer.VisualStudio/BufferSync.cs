// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Threading;
using Newtonsoft.Json.Linq;
using WpfNT.Designer.Hosts;

namespace WpfNT.Designer.VisualStudio;

/// <summary>
/// Keeps a Visual Studio text buffer and the server's copy of a designer document equal (as in VS Code and
/// Rider). The buffer is the source of truth and the document data in the Running Document Table, so dirty state,
/// save and undo are Visual Studio's: designer edits (<c>document/sourceChanged</c>) become text edits on the buffer;
/// buffer changes (typing, undo, redo) go to the server as <c>document/update</c>. If the buffer moved on since the
/// text both last agreed on, a designer edit is not applied and the buffer is sent instead.
/// <para>
/// Other files (Phase 16g): the server reads them through <c>host/readFile</c> (the buffer of a document open in
/// the Running Document Table) and edits them through <c>host/editFile</c>, which carries this document's edit of the
/// same designer step too. Both go into one linked undo transaction (<see cref="IVsLinkedUndoTransactionManager"/>,
/// local: a global one saves the files), so Visual Studio's undo reverts both files in one step. A file that is not open is opened in an editor,
/// and nothing is saved. Not tried in Visual Studio (Linux only); type-checked.
/// </para>
/// </summary>
internal sealed class BufferSync : IDisposable
{
    private readonly JoinableTaskFactory jtf;
    private readonly ITextBuffer buffer;
    private readonly RpcConnection rpc;
    private readonly int documentId;
    private readonly string path;
    private readonly IServiceProvider services;
    private readonly ITextDocument? textDocument;
    private string agreed;
    private bool applying;
    private int changeVersion;
    private bool synced;

    public BufferSync(JoinableTaskFactory jtf, ITextBuffer buffer, RpcConnection rpc, int documentId, string path, IServiceProvider services)
    {
        this.services = services;
        this.jtf = jtf;
        this.buffer = buffer;
        this.rpc = rpc;
        this.documentId = documentId;
        this.path = path;
        agreed = buffer.CurrentSnapshot.GetText();
        rpc.On("document/sourceChanged", p =>
        {
            // Edits of another file (a new handler's code-behind, App.xaml of a new resource) are on disk already.
            if (p["documentId"]?.Value<int>() != documentId || !TextSync.IsSameFile(p["path"]?.Value<string>(), this.path))
            {
                return;
            }

            TextChange[] edits = [.. ((JArray?)p["edits"] ?? []).Select(e => new TextChange(e["start"]!.Value<int>(), e["length"]!.Value<int>(), e["newText"]!.Value<string>()!))];
            string? baseHash = p["baseHash"]?.Value<string>();
            jtf.RunAsync(async () =>
            {
                await jtf.SwitchToMainThreadAsync();
                await ApplyServerEditsAsync(edits, baseHash);
            }).FileAndForget("WpfNT.Designer/ApplyServerEdits");
        });
        rpc.OnRequest("host/readFile", async p =>
        {
            await jtf.SwitchToMainThreadAsync();
            return OpenBuffer(p["path"]?.Value<string>() ?? string.Empty, open: false) is { } open
                ? new JObject { ["text"] = open.CurrentSnapshot.GetText() }
                : new JObject();
        });
        rpc.OnRequest("host/editFile", EditFileAsync);

        // An agent's open_document (MCP): the file in the WPF NT designer, or its designer brought forward.
        rpc.OnRequest("host/openDocument", async p =>
        {
            await jtf.SwitchToMainThreadAsync();
            string file = p["path"]?.Value<string>() ?? string.Empty;
            if (!file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(file))
            {
                return new JObject { ["opened"] = false, ["message"] = $"{System.IO.Path.GetFileName(file)} is not a .xaml file that exists." };
            }

            VsShellUtilities.OpenDocumentWithSpecificEditor(services, file, new Guid(PackageIds.EditorFactoryGuidString), VSConstants.LOGVIEWID_Primary, out _, out _, out Microsoft.VisualStudio.Shell.Interop.IVsWindowFrame frame);
            frame?.Show();
            return new JObject { ["opened"] = frame is not null };
        });
        buffer.Changed += OnBufferChanged;
        if (buffer.Properties.TryGetProperty(typeof(ITextDocument), out ITextDocument textDocument))
        {
            this.textDocument = textDocument;
            textDocument.FileActionOccurred += OnFileAction;
        }
    }

    /// <summary>Attaches to the document and sends the buffer, which can differ from the file the server read.</summary>
    /// <summary>Gets whether the buffer is the text the server has, so the server's offsets are the buffer's.</summary>
    public bool InSync => !applying && buffer.CurrentSnapshot.GetText() == agreed;

    public async Task StartAsync()
    {
        await rpc.RequestAsync("document/attach", new JObject { ["documentId"] = documentId }).ConfigureAwait(false);
        await jtf.SwitchToMainThreadAsync();
        await SendAsync(force: true);
    }

    public void Dispose()
    {
        buffer.Changed -= OnBufferChanged;
        if (textDocument is not null)
        {
            textDocument.FileActionOccurred -= OnFileAction;
        }

        rpc.Dispose();
    }

    // The file was loaded again from disk (a reload, an undo of changes in Git) to the text the server already has: no
    // buffer change is sent, yet the split view's pane can show typing that did not parse and never reached the buffer.
    // The buffer goes to the server anyway, which tells its other clients to read the text again.
    private void OnFileAction(object sender, TextDocumentFileActionEventArgs e)
    {
        if ((e.FileActionType & FileActionTypes.ContentLoadedFromDisk) == 0 || applying)
        {
            return;
        }

        jtf.RunAsync(async () =>
        {
            await jtf.SwitchToMainThreadAsync();
            if (buffer.CurrentSnapshot.GetText() == agreed)
            {
                await SendAsync(force: true, refresh: true);
            }
        }).FileAndForget("WpfNT.Designer/SendReloaded");
    }

    // Typing sends the buffer once it pauses (150 ms).
    private void OnBufferChanged(object sender, TextContentChangedEventArgs e)
    {
        if (applying)
        {
            return;
        }

        int version = ++changeVersion;
        jtf.RunAsync(async () =>
        {
            await Task.Delay(150).ConfigureAwait(false);
            await jtf.SwitchToMainThreadAsync();
            if (version == changeVersion)
            {
                await SendAsync(force: false);
            }
        }).FileAndForget("WpfNT.Designer/SendBuffer");
    }

    // A refresh (after a reload to the agreed text, which the server should have) is not the buffer moving on: refused as
    // stale, a designer edit reached the server first and its document/sourceChanged, on the agreed text, is on its way.
    // The agreed text stays and nothing is sent again, so that edit applies to the buffer instead of being overwritten.
    private async Task SendAsync(bool force, bool refresh = false)
    {
        string text = buffer.CurrentSnapshot.GetText();
        if (!force && text == agreed)
        {
            return;
        }

        if (refresh && text != agreed)
        {
            await SendAsync(force: false); // the buffer moved on since the reload: an ordinary send
            return;
        }

        // After the first sync the update names the text it was computed against (Phase 16g): when a designer edit
        // reached the server first, the server refuses it with its text; the buffer is then sent again against that.
        var parameters = new JObject { ["documentId"] = documentId, ["text"] = text };
        if (synced)
        {
            parameters["baseHash"] = TextSync.Hash(agreed);
        }

        synced = true;
        agreed = text;
        JToken? result = await rpc.RequestAsync("document/update", parameters).ConfigureAwait(true);
        if (refresh && result?["stale"]?.Value<bool>() == true)
        {
            return;
        }

        if (result?["stale"]?.Value<bool>() == true && result["text"]?.Value<string>() is { } server)
        {
            await jtf.SwitchToMainThreadAsync();
            agreed = server;
            if (buffer.CurrentSnapshot.GetText() != server)
            {
                await SendAsync(force: true);
            }
        }
        else if (result?["rebased"]?.Value<bool>() == true && result["text"]?.Value<string>() is { } rebased)
        {
            // Phase 16h: the server re-applied designer edits this buffer lacked on the text sent.
            await jtf.SwitchToMainThreadAsync();
            switch (TextSync.RebasedActionFor(buffer.CurrentSnapshot.GetText(), text, rebased))
            {
                case RebasedAction.Agree:
                    agreed = rebased;
                    break;
                case RebasedAction.Apply:
                    await ApplyServerEditsAsync([TextSync.Diff(text, rebased)], TextSync.Hash(text));
                    break;
                default:
                    await SendAsync(force: false); // against the text sent: the server rebases again
                    break;
            }
        }
    }

    // The text buffer of a file open in Visual Studio; with open, the file is opened in its editor first when it is not.
    private ITextBuffer? OpenBuffer(string file, bool open)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var table = new RunningDocumentTable(services);
        object? data = table.FindDocument(file);
        if (data is null && open)
        {
            VsShellUtilities.OpenDocument(services, file);
            data = table.FindDocument(file);
        }

        if (data is not IVsTextBuffer text || services.GetService(typeof(SComponentModel)) is not IComponentModel model)
        {
            return null;
        }

        return model.GetService<IVsEditorAdaptersFactoryService>().GetDocumentBuffer(text);
    }

    // host/editFile: the other file's edit and this document's in one global linked undo transaction; nothing when either
    // buffer is no longer the text the server computed the edit against (this buffer is then sent, afterwards: the server
    // holds its request gate until it has the answer).
    private async Task<JToken> EditFileAsync(JObject p)
    {
        await jtf.SwitchToMainThreadAsync();
        string file = p["path"]?.Value<string>() ?? string.Empty;
        TextChange[] edits = Changes(p["edits"]);
        TextChange[]? own = p["documentId"]?.Value<int>() == documentId && p["documentEdits"] is JArray { Count: > 0 } ? Changes(p["documentEdits"]) : null;
        JObject Refuse(string message)
        {
            if (own is not null)
            {
                jtf.RunAsync(async () =>
                {
                    await Task.Yield();
                    await jtf.SwitchToMainThreadAsync();
                    await SendAsync(force: true);
                }).FileAndForget("WpfNT.Designer/SendBuffer");
            }

            return new JObject { ["applied"] = false, ["message"] = message };
        }

        ITextBuffer? other = OpenBuffer(file, open: true);
        if (other is null)
        {
            return Refuse($"{System.IO.Path.GetFileName(file)} could not be opened as text.");
        }

        string before = other.CurrentSnapshot.GetText();
        if (TextSync.Hash(before) != p["baseHash"]?.Value<string>())
        {
            return Refuse($"{System.IO.Path.GetFileName(file)} changed in the editor meanwhile; try again.");
        }

        // The document's edit applies to the buffer as it is when the server computed it against this buffer (a retry
        // after a refusal, Phase 16h), else to the agreed text when the buffer has not moved on.
        string current = buffer.CurrentSnapshot.GetText();
        string? documentBaseHash = p["documentBaseHash"]?.Value<string>();
        string? baseText = own is null ? null
            : documentBaseHash is not null && TextSync.Hash(current) == documentBaseHash ? current
            : current == agreed && (documentBaseHash is null || TextSync.Hash(agreed) == documentBaseHash) ? agreed
            : null;
        if (own is not null && baseText is null)
        {
            string message = $"{System.IO.Path.GetFileName(path)} changed in the editor meanwhile; try again.";
            if (current == agreed)
            {
                return Refuse(message);
            }

            // Typed meanwhile: the buffer goes back with the refusal and is agreed on, not sent; the server
            // re-applies its edit on it and asks again, or takes it.
            agreed = current;
            return new JObject { ["applied"] = false, ["message"] = message, ["documentText"] = current };
        }

        if (services.GetService(typeof(SVsLinkedUndoTransactionManager)) is not IVsLinkedUndoTransactionManager linked)
        {
            return Refuse("Visual Studio's linked undo is not available.");
        }

        // A local (non-global) linked transaction: both documents are open in editors here, and a global one
        // made Visual Studio save both files at once, unsaved edits included, instead of leaving them dirty.
        ErrorHandler.ThrowOnFailure(linked.OpenLinkedUndo((uint)LinkedTransactionFlags.mdtDefault, p["label"]?.Value<string>() ?? "Designer edit"));
        bool done = false;
        string? next = null;
        try
        {
            TextChange otherChange = TextSync.Diff(before, TextSync.Apply(before, edits));
            using (ITextEdit edit = other.CreateEdit())
            {
                edit.Replace(otherChange.Start, otherChange.Length, otherChange.NewText);
                edit.Apply();
            }

            if (own is not null && baseText is not null)
            {
                next = TextSync.Apply(baseText, own);
                TextChange change = TextSync.Diff(baseText, next);
                applying = true;
                try
                {
                    using ITextEdit edit = buffer.CreateEdit();
                    edit.Replace(change.Start, change.Length, change.NewText);
                    edit.Apply();
                }
                finally
                {
                    applying = false;
                }
            }

            done = true;
        }
        finally
        {
            if (done)
            {
                linked.CloseLinkedUndo();
            }
            else
            {
                linked.AbortLinkedUndo();
            }
        }

        if (next is not null)
        {
            if (buffer.CurrentSnapshot.GetText() == next)
            {
                agreed = next;
            }
            else
            {
                jtf.RunAsync(async () =>
                {
                    await Task.Yield();
                    await jtf.SwitchToMainThreadAsync();
                    await SendAsync(force: false);
                }).FileAndForget("WpfNT.Designer/SendBuffer");
            }
        }

        return new JObject { ["applied"] = true };
    }

    private static TextChange[] Changes(JToken? edits) =>
        [.. ((JArray?)edits ?? []).Select(e => new TextChange(e["start"]!.Value<int>(), e["length"]!.Value<int>(), e["newText"]!.Value<string>()!))];

    private ITextUndoHistory? UndoHistory() =>
        services.GetService(typeof(SComponentModel)) is IComponentModel model
            ? model.GetService<ITextBufferUndoManagerProvider>()?.GetTextBufferUndoManager(buffer)?.TextBufferUndoHistory
            : null;

    private async Task ApplyServerEditsAsync(TextChange[] edits, string? baseHash)
    {
        await jtf.SwitchToMainThreadAsync();
        if (buffer.CurrentSnapshot.GetText() != agreed)
        {
            await SendAsync(force: false); // the buffer changed meanwhile: it wins
            return;
        }

        if (baseHash is not null && TextSync.Hash(agreed) != baseHash)
        {
            await SendAsync(force: true); // the server's text is not the agreed one (Phase 16g): resync, apply nothing
            return;
        }

        string next = TextSync.Apply(agreed, edits);
        TextChange change = TextSync.Diff(agreed, next);
        applying = true;
        try
        {
            // One undoable text edit in the buffer's own undo history, named for the designer in the Undo list
            // instead of "Text Buffer Change".
            using ITextUndoTransaction? transaction = UndoHistory()?.CreateTransaction("WPF NT Designer Edit");
            using (ITextEdit edit = buffer.CreateEdit())
            {
                edit.Replace(change.Start, change.Length, change.NewText);
                edit.Apply();
            }

            transaction?.Complete();
        }
        finally
        {
            applying = false;
        }

        if (buffer.CurrentSnapshot.GetText() == next)
        {
            agreed = next;
        }
        else
        {
            await SendAsync(force: false);
        }
    }
}
