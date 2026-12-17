// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import * as vscode from 'vscode';
import { RpcClient } from './rpc';
import type { DesignerServer, ServerManager } from './server';
import type { ServerSnapOptions, SnapMirror, SnapOptions } from './snapping';
import { pathKey, SourceSync } from './sync';
import { clientHtml, clientOptions, webSocketOrigin } from './webview';

/** One open designer: a XAML TextDocument shown by the web client in a webview panel. */
/**
 * Opens a file at a line (Phase 9f): the designer page's links to a problem's XAML or to the line of the user's code
 * that threw. Only existing files are opened; the line and column are 1-based and clamped by VS Code.
 */
export async function revealSource(path: string, line?: number, column?: number): Promise<vscode.TextEditor | undefined> {
  const uri = vscode.Uri.file(path);
  try {
    if ((await vscode.workspace.fs.stat(uri)).type !== vscode.FileType.File) return undefined;
  } catch {
    return undefined;
  }

  const position = new vscode.Position(Math.max(0, (line ?? 1) - 1), Math.max(0, (column ?? 1) - 1));
  // The XAML opens beside the designer (as the toolbar's XAML button does); other files too, so the designer stays.
  return vscode.window.showTextDocument(uri, { viewColumn: vscode.ViewColumn.Beside, preview: false, selection: new vscode.Range(position, position) });
}

/** A message a designer page posts to the extension (the web client's `HostMessage`, read defensively). */
export interface PageMessage {
  type: string;
  documentId?: number;
  message?: string;
  name?: string;
  path?: unknown;
  line?: unknown;
  column?: unknown;
  templateKey?: unknown;
  decoder?: unknown;
}

/** A problem the server reports (the protocol's `Diagnostic`, the fields the Problems view shows). */
export interface ProblemDiagnostic {
  severity: string;
  message: string;
  code?: string;
  path?: string;
  line?: number;
  column?: number;
}

function severity(value: string): vscode.DiagnosticSeverity {
  return value === 'error' ? vscode.DiagnosticSeverity.Error : value === 'warning' ? vscode.DiagnosticSeverity.Warning : vscode.DiagnosticSeverity.Information;
}

export class Designer implements vscode.Disposable {
  documentId: number | undefined;
  sync: SourceSync | undefined;
  rpc: RpcClient | undefined;
  error: string | undefined;
  /**
   * Where the page decoded its first full frame (Phase 16i): 'worker' when the webview's content security policy lets
   * the frame decoding worker run, 'main' when the client fell back to the main thread.
   */
  firstFrameDecoder: 'worker' | 'main' | undefined;
  private readonly opened = new vscode.EventEmitter<Designer>();
  private detachSnapping: (() => void) | undefined;
  // The files this designer's problems are shown on in the Problems view.
  private problemUris: vscode.Uri[] = [];

  /** Fires when the web client opened the document and the buffer sync started. */
  readonly onDidOpen = this.opened.event;

  /** Whether the panel was closed. */
  disposed = false;

  /** When the designer last started a new server by itself after its server stopped (Date.now()), or 0. */
  restartedAt = 0;

  constructor(readonly document: vscode.TextDocument, readonly panel: vscode.WebviewPanel, public server: DesignerServer, private readonly snapping?: SnapMirror, private readonly problems?: vscode.DiagnosticCollection) {}

  /** Whether the designer's server has stopped (crashed, or was stopped to apply new settings). */
  serverExited = false;

  /** Sets the server's snapping options (the settings changed); undefined when the connection is closed. */
  async setSnapping(options: SnapOptions): Promise<ServerSnapOptions | undefined> {
    return this.rpc?.isOpen ? this.rpc.request<ServerSnapOptions>('designer/options', options) : undefined;
  }

  dispose(): void {
    this.disposed = true;
    this.detach();
    this.opened.dispose();
    this.showProblems([]);
  }

  /** Lets go of the server's document: the buffer sync, the connection and the snapping mirror (its server stopped). */
  detach(): void {
    this.sync?.dispose();
    this.sync = undefined;
    this.rpc?.close();
    this.rpc = undefined;
    this.documentId = undefined;
    this.detachSnapping?.();
    this.detachSnapping = undefined;
  }

  /**
   * Shows the document's problems in VS Code's Problems view: each at its file (the document's when the
   * server names none) and its 1-based line and column; problems without a line sit on the first line.
   */
  showProblems(diagnostics: readonly ProblemDiagnostic[]): void {
    if (!this.problems) return;
    for (const uri of this.problemUris) this.problems.delete(uri);
    const byFile = new Map<string, { uri: vscode.Uri; items: vscode.Diagnostic[] }>();
    for (const d of diagnostics) {
      const uri = typeof d.path === 'string' && d.path ? vscode.Uri.file(d.path) : this.document.uri;
      const line = Math.max(0, (d.line ?? 1) - 1);
      const column = Math.max(0, (d.column ?? 1) - 1);
      const item = new vscode.Diagnostic(new vscode.Range(line, column, line, d.column ? column + 1 : Number.MAX_SAFE_INTEGER), d.message, severity(d.severity));
      item.source = 'WPF NT Designer';
      if (d.code) item.code = d.code;
      const key = pathKey(uri.fsPath);
      const entry = byFile.get(key) ?? { uri, items: [] };
      entry.items.push(item);
      byFile.set(key, entry);
    }

    this.problemUris = [...byFile.values()].map(e => e.uri);
    for (const { uri, items } of byFile.values()) this.problems.set(uri, items);
  }

  /**
   * Moves the caret of the visible text editors of this document to an element's tag, as Visual Studio's
   * split view does. Only editors already shown move (none is opened or focused), and a caret already inside the
   * element stays where it is.
   */
  async revealElement(componentId: string): Promise<void> {
    const editors = vscode.window.visibleTextEditors.filter(e => e.document === this.document);
    if (editors.length === 0 || !this.rpc?.isOpen || this.documentId === undefined) return;
    // The outline's offsets are the server's text: while the buffer has typing the server has not taken yet (a slow
    // machine), wait a little for the two to agree rather than drop the selection.
    for (let wait = 0; !this.sync?.inSync && wait < 30; wait++) await new Promise(r => setTimeout(r, 100));
    let nodes: { componentId: string; sourceStart?: number; sourceLength?: number }[];
    try {
      nodes = (await this.rpc.request<{ nodes: typeof nodes }>('document/outline', { documentId: this.documentId })).nodes;
    } catch {
      return;
    }

    const node = nodes.find(n => n.componentId === componentId);
    if (node?.sourceStart === undefined || !this.sync?.inSync) return;
    const start = this.document.positionAt(node.sourceStart);
    const end = this.document.positionAt(node.sourceStart + (node.sourceLength ?? 0));
    const span = new vscode.Range(start, end);
    for (const editor of editors) {
      if (span.contains(editor.selection.active)) continue;
      editor.selection = new vscode.Selection(start, start);
      editor.revealRange(new vscode.Range(start, start), vscode.TextEditorRevealType.InCenterIfOutsideViewport);
    }
  }

  async attach(documentId: number): Promise<void> {
    this.documentId = documentId;
    // This connection keeps the buffer in sync and edits other files' buffers for the server (Phase 16g).
    this.rpc = await RpcClient.connect(this.server.port, this.server.token, 'light', { hostEditsFiles: true });
    // The snapping options (Phase 16b): the settings follow the toolbar's buttons, and the server takes the
    // settings (it may have started before they last changed). The mirror sends once per server, not per designer.
    if (this.snapping) {
      const mirror = this.snapping;
      this.rpc.on('designer/optionsChanged', p => mirror.notified(this.server, (p as { options: ServerSnapOptions }).options));
      this.detachSnapping?.();
      this.detachSnapping = mirror.attach(this.server, options => this.setSnapping(options));
      mirror.forgetOnExit(this.server, this.server.exited);
    }
    // The document's problems: the server sends them on attach when there are any, then on every change.
    this.rpc.on('diagnostics/update', p => {
      const params = p as { documentId?: number; diagnostics?: ProblemDiagnostic[] };
      if (params.documentId === documentId && Array.isArray(params.diagnostics)) this.showProblems(params.diagnostics);
    });
    // The caret follows the selection: a text editor showing the XAML moves to the selected element's tag.
    this.rpc.on('selection/changed', p => {
      const params = p as { documentId?: number; primaryId?: string };
      if (params.documentId === documentId && typeof params.primaryId === 'string') void this.revealElement(params.primaryId);
    });
    this.sync = new SourceSync(this.document, this.rpc, documentId);
    await this.sync.start();
    this.opened.fire(this);
  }
}

/**
 * The designer as a custom editor for `*.xaml`: a CustomTextEditorProvider, so the file stays a VS Code
 * TextDocument whose undo, dirty state, save and git integration are VS Code's own.
 */
export class DesignerEditorProvider implements vscode.CustomTextEditorProvider {
  static readonly viewType = 'wpfnt.designer';

  private readonly designers = new Set<Designer>();
  // Templates to enter when a designer opens (Phase 15h): file path (lower case) to key, set by openDesigner.
  private readonly pendingTemplates = new Map<string, string>();
  private readonly changed = new vscode.EventEmitter<Designer | undefined>();
  private activeDesigner: Designer | undefined;

  /** Fires when the active designer changes or finishes opening (the panels follow it). */
  readonly onDidChangeActive = this.changed.event;

  constructor(private readonly clientRoot: vscode.Uri, private readonly servers: ServerManager, private readonly log: Pick<vscode.OutputChannel, 'appendLine'>, private readonly snapping?: SnapMirror, private readonly problems?: vscode.DiagnosticCollection) {}

  /**
   * The toolbar's toolbox, outline and properties buttons: the view opens, or closes when it is on screen. Set by the
   * extension, which has the views.
   */
  toggleView?: (kind: 'toolbox' | 'outline' | 'properties') => Promise<void>;

  get active(): Designer | undefined {
    return this.activeDesigner;
  }

  get all(): readonly Designer[] {
    return [...this.designers];
  }

  async resolveCustomTextEditor(document: vscode.TextDocument, panel: vscode.WebviewPanel): Promise<void> {
    panel.webview.options = clientOptions(this.clientRoot);
    // The WPF NT mark on the designer's tab, where VS Code shows a custom editor's own icon (the media folder holds the client).
    panel.iconPath = {
      light: vscode.Uri.joinPath(this.clientRoot, '..', 'designer-light.svg'),
      dark: vscode.Uri.joinPath(this.clientRoot, '..', 'designer-dark.svg'),
    };
    let server: DesignerServer;
    try {
      server = await this.servers.forFile(document.uri.fsPath);
    } catch (e) {
      const message = e instanceof Error ? e.message : String(e);
      // The designer's area says why: no floating notification beside it.
      panel.webview.html = errorHtml(message);
      return;
    }

    const designer = new Designer(document, panel, server, this.snapping, this.problems);
    this.designers.add(designer);
    this.watch(designer, server);
    designer.onDidOpen(d => {
      if (panel.active) this.setActive(d);
    });
    panel.onDidChangeViewState(() => {
      if (panel.active) this.setActive(designer);
    });
    panel.onDidDispose(() => {
      this.designers.delete(designer);
      designer.dispose();
      if (this.activeDesigner === designer) this.setActive(undefined);
      // The server of a project whose designers are all closed stops (a new one starts with the next designer).
      if (![...this.designers].some(d => d.server === designer.server)) this.servers.stop(designer.server);
    });
    panel.webview.onDidReceiveMessage((message: PageMessage) => this.receive(designer, document, message));

    const origin = await webSocketOrigin(server);
    const template = this.pendingTemplates.get(pathKey(document.uri.fsPath));
    this.pendingTemplates.delete(pathKey(document.uri.fsPath));
    panel.webview.html = clientHtml(panel.webview, this.clientRoot, origin, server, { file: document.uri.fsPath, ...(template ? { template } : {}) });
  }

  /**
   * Starts a new server for a designer whose server stopped, and loads the document again in its page (Reload Designer,
   * or by itself when the server crashed). Resolves true when the page was given the new server.
   */
  async restart(designer: Designer): Promise<boolean> {
    designer.detach();
    this.servers.forget(designer.server);
    let server: DesignerServer;
    try {
      server = await this.servers.forFile(designer.document.uri.fsPath);
    } catch (e) {
      if (!designer.disposed) designer.panel.webview.html = errorHtml(e instanceof Error ? e.message : String(e));
      return false;
    }

    if (designer.disposed) return false;
    designer.server = server;
    designer.serverExited = false;
    this.watch(designer, server);
    const origin = await webSocketOrigin(server);
    designer.panel.webview.html = clientHtml(designer.panel.webview, this.clientRoot, origin, server, { file: designer.document.uri.fsPath });
    return true;
  }

  /**
   * When a designer's server stops while the designer is open, a new one starts and the page loads the document
   * again. A server that stops again within a minute of such a restart is left stopped (it would crash in a loop):
   * the page then says so, and Reload Designer starts it.
   */
  private watch(designer: Designer, server: DesignerServer): void {
    void server.exited.then(() => {
      if (designer.disposed || designer.server !== server || this.servers.isDisposed) return;
      designer.serverExited = true;
      const crashed = !this.servers.wasStopped(server);
      if (crashed && Date.now() - designer.restartedAt < 60_000) {
        this.log.appendLine('The designer server stopped again soon after a restart: it is not restarted by itself. Run "WPF NT: Reload Designer" to start it.');
        designer.detach();
        designer.panel.webview.html = stoppedHtml();
        return;
      }

      if (crashed) {
        designer.restartedAt = Date.now();
        this.log.appendLine('The designer server stopped: starting a new one.');
      }
      void this.restart(designer).then(() => {
        if (designer.panel.active) this.setActive(designer);
      });
    });
  }

  /**
   * Handles a message of a designer page (also what the extension's tests call to act as the page): `opened`, the
   * toolbar's XAML button, `openDesigner`, `reveal`, `openCode` (Phase 16q), `framePainted` and `error`.
   */
  async receive(designer: Designer, document: vscode.TextDocument, message: PageMessage): Promise<void> {
    if (message.type === 'opened' && typeof message.documentId === 'number') {
      try {
        await designer.attach(message.documentId);
      } catch (e) {
        designer.error = e instanceof Error ? e.message : String(e);
        this.log.appendLine(`Designer sync failed: ${designer.error}`);
      }
    } else if (message.type === 'command' && (message as { name?: string }).name === 'showSource') {
      // The toolbar's XAML button: the text editor beside the designer.
      await vscode.window.showTextDocument(document, { viewColumn: vscode.ViewColumn.Beside, preview: false });
    } else if (message.type === 'command' && ['toggleToolbox', 'toggleOutline', 'toggleProperties'].includes((message as { name?: string }).name ?? '')) {
      const name = (message as { name: string }).name;
      await this.toggleView?.(name === 'toggleToolbox' ? 'toolbox' : name === 'toggleOutline' ? 'outline' : 'properties');
    } else if (message.type === 'command' && (message as { name?: string }).name === 'properties') {
      // F4 in the designer: the Properties view.
      await vscode.commands.executeCommand('wpfntDesigner.properties.focus');
    } else if (message.type === 'openDesigner' && typeof message.path === 'string' && typeof message.templateKey === 'string') {
      await this.openDesigner(message.path, message.templateKey);
    } else if ((message.type === 'reveal' || message.type === 'openCode') && typeof message.path === 'string') {
      // A problem's location, or the code-behind at a handler or View Code (openCode; Phase 16q): the editor at the place.
      const number = (value: unknown): number | undefined => (typeof value === 'number' && Number.isInteger(value) && value > 0 ? value : undefined);
      await revealSource(message.path, number(message.line), number(message.column));
    } else if (message.type === 'framePainted' && (message.decoder === 'worker' || message.decoder === 'main')) {
      designer.firstFrameDecoder = message.decoder;
    } else if (message.type === 'error') {
      designer.error = message.message;
    }
  }

  /**
   * Opens the designer of a file on one of its templates (Phase 15h): Edit Current found the control's template in
   * App.xaml or a resource dictionary. When that designer is open already, it comes up and enters the template.
   */
  async openDesigner(path: string, templateKey: string): Promise<void> {
    const open = [...this.designers].find(d => pathKey(d.document.uri.fsPath) === pathKey(path));
    if (open) {
      open.panel.reveal();
      await open.panel.webview.postMessage({ type: 'enterTemplate', templateKey });
      return;
    }

    this.pendingTemplates.set(pathKey(path), templateKey);
    await vscode.commands.executeCommand('vscode.openWith', vscode.Uri.file(path), DesignerEditorProvider.viewType);
  }

  private setActive(designer: Designer | undefined): void {
    this.activeDesigner = designer;
    this.changed.fire(designer);
  }
}

/** The page of a designer whose server stopped again soon after a restart: Reload Designer starts a new one. */
export function stoppedHtml(): string {
  return errorHtml('The designer server stopped. Run "WPF NT: Reload Designer" (or reopen the file) to start it again.')
    .replace('The WPF NT Designer could not start', 'The WPF NT Designer stopped')
    .replace('The designer server for this file did not start, so the document cannot be shown.', 'The designer server for this file stopped twice in a short time, so it was not started again by itself.');
}

/**
 * The page of a designer whose server could not start: the error page's look (the client's own page is not
 * there to show it), in VS Code's colours. No script: the editor can be reopened once the cause is fixed.
 */
export function errorHtml(message: string): string {
  const text = message.replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c]!);
  const style = `body{margin:0;padding:40px 32px;font:13px/1.5 var(--vscode-font-family,system-ui);color:var(--vscode-foreground);background:var(--vscode-editor-background)}
main{max-width:880px;margin:0 auto;display:flex;gap:16px;align-items:flex-start}
.icon{flex:none;width:44px;height:44px;border-radius:50%;display:grid;place-items:center;color:var(--vscode-errorForeground,#f14c4c);background:color-mix(in srgb,var(--vscode-errorForeground,#f14c4c) 14%,transparent);font-size:22px;font-weight:600}
h1{margin:0 0 4px;font-size:20px;font-weight:600;line-height:1.3}
p{margin:0 0 4px;max-width:72ch}.muted{color:var(--vscode-descriptionForeground)}
.card{margin-top:16px;padding:14px 16px;border:1px solid var(--vscode-widget-border,var(--vscode-panel-border,#8884));border-radius:8px;background:var(--vscode-editorWidget-background);overflow-wrap:anywhere;font-weight:600}`;
  return `<!doctype html><html><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'"><style>${style}</style></head><body><main><div class="icon" aria-hidden="true">!</div><div><h1>The WPF NT Designer could not start</h1><p class="muted">The designer server for this file did not start, so the document cannot be shown. The XAML is untouched: reopen the file with the designer once the cause is fixed. The WPF NT Designer output channel may say more.</p><div class="card" role="alert">${text}</div></div></main></body></html>`;
}
