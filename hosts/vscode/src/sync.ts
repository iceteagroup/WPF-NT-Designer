// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { createHash } from 'node:crypto';
import { realpathSync } from 'node:fs';
import { basename, isAbsolute, relative, sep } from 'node:path';
import * as vscode from 'vscode';
import type { RpcClient } from './rpc';

/**
 * A file path as a key for comparing paths: separators made the same, lower case where the OS's file system
 * ignores case (Windows, macOS), as it is on Linux.
 */
export function pathKey(file: string): string {
  const norm = file.replace(/\\/g, '/').replace(/\/+$/, '');
  return process.platform === 'win32' || process.platform === 'darwin' ? norm.toLowerCase() : norm;
}

/** Whether a `document/sourceChanged` path names this file (no path: the document's own file). */
export function isSameFile(path: string | undefined, file: string): boolean {
  if (!path) return true;
  return pathKey(path) === pathKey(file);
}

interface TextEdit {
  start: number;
  length: number;
  newText: string;
}

/** The SHA-256 of a text's UTF-8 bytes, lower-case hex (`host/editFile`'s base hash). */
export function textHash(text: string): string {
  return createHash('sha256').update(text, 'utf8').digest('hex');
}

interface EditFileParams {
  path: string;
  edits: TextEdit[];
  baseHash: string;
  documentId: number;
  documentEdits?: TextEdit[];
  documentBaseHash?: string;
  label?: string;
}

/** The file a server request names, refused unless it is in one of the workspace's folders (defence in depth). */
export function workspaceFile(path: unknown): vscode.Uri {
  if (typeof path !== 'string' || path.length === 0) throw new Error('No file named.');
  const uri = vscode.Uri.file(path);
  if (vscode.workspace.getWorkspaceFolder(uri)) return uri;
  // The same file under another spelling of the folder (a Windows 8.3 short name such as RUNNER~1, other letter case,
  // or a macOS symbolic link such as /var for /private/var): compare the real paths, and answer with the workspace's
  // spelling so that the file's open buffer is the one edited.
  const real = realPath(path);
  for (const folder of vscode.workspace.workspaceFolders ?? []) {
    const rel = relative(realPath(folder.uri.fsPath), real);
    if (rel.length > 0 && !rel.startsWith('..') && !isAbsolute(rel)) return vscode.Uri.joinPath(folder.uri, ...rel.split(sep));
  }
  throw new Error(`${basename(path)} is not in the workspace.`);
}

/** A path with its links and short names resolved, or the path itself when it does not exist. */
function realPath(path: string): string {
  try {
    return realpathSync.native(path);
  } catch {
    return path;
  }
}

/** Applies offset edits (in order, each on the result of the previous) to a string. */
export function applyEdits(text: string, edits: readonly TextEdit[]): string {
  let result = text;
  for (const e of edits) result = result.slice(0, e.start) + e.newText + result.slice(e.start + e.length);
  return result;
}

/**
 * Keeps a VS Code TextDocument and the server's copy of a designer document the same. The buffer is the
 * source of truth: the designer's edits arrive as `document/sourceChanged` and are applied as WorkspaceEdits (so VS
 * Code's undo, dirty state and git see them); changes made in VS Code (typing, undo, redo, a checkout) go to the
 * server as `document/update`. When the buffer moved on since the text both last agreed on, a server edit is not
 * applied and the buffer is sent instead.
 *
 * Other files (Phase 16g): the server reads them through `host/readFile` (the buffer of an open document, so
 * unsaved changes count) and edits them through `host/editFile`, which carries this document's own edit of the same
 * designer step too. Both go into one WorkspaceEdit, so VS Code's undo reverts both files in one step. The other file
 * is opened as a document when needed and never saved: the user saves it, as every designer edit.
 */
// How long after a buffer became clean without a change of text its save may still be reported (onDidSaveTextDocument
// follows the dirty change); a clean buffer that saw no save in this time was reverted.
const SAVE_WINDOW_MS = 250;

export class SourceSync implements vscode.Disposable {
  private agreed: string;
  // Edits of the designer being applied to the buffer (a server edit and a host/editFile can overlap).
  private applying = 0;
  private sentOnce = false;
  private queue: Promise<void> = Promise.resolve();
  private timer: NodeJS.Timeout | undefined;
  private readonly subscriptions: vscode.Disposable[] = [];

  /** Fires after each server edit was applied to the buffer, or a buffer change was sent (for tests). */
  readonly onDidSync = new vscode.EventEmitter<'applied' | 'sent'>();

  /** Whether the buffer is the text the server has (offsets of the server's spans are the buffer's). */
  get inSync(): boolean {
    return this.applying === 0 && this.document.getText() === this.agreed;
  }

  constructor(
    private readonly document: vscode.TextDocument,
    private readonly rpc: RpcClient,
    readonly documentId: number,
  ) {
    this.agreed = document.getText();
    rpc.on('document/sourceChanged', p => {
      const params = p as { documentId: number; path?: string; edits: TextEdit[]; baseHash?: string };
      // Edits of another file (the code-behind of a new event handler, App.xaml of a new resource) are on disk already
      // or came with host/editFile; they never belong in this buffer.
      if (params.documentId === documentId && isSameFile(params.path, document.uri.fsPath)) this.enqueue(() => this.applyServerEdits(params.edits, params.baseHash));
    });
    rpc.onRequest('host/readFile', async p => {
      const uri = workspaceFile((p as { path?: unknown }).path);
      const open = vscode.workspace.textDocuments.find(d => d.uri.scheme === 'file' && isSameFile(uri.fsPath, d.uri.fsPath));
      return open ? { text: open.getText() } : {};
    });
    // Answered at once, not behind the queue: the queue can hold a send() whose document/update waits on the server for
    // the very request that waits for this answer. The hashes keep it from applying anything on a stale base.
    rpc.onRequest('host/editFile', p => this.editFile(p as EditFileParams));
    // An agent's open_document (MCP): the file in the designer, or its designer brought forward.
    rpc.onRequest('host/openDocument', async p => {
      const uri = workspaceFile((p as { path?: unknown }).path);
      if (!uri.fsPath.toLowerCase().endsWith('.xaml')) return { opened: false, message: `${basename(uri.fsPath)} is not a .xaml file.` };
      void vscode.commands.executeCommand('vscode.openWith', uri, 'wpfnt.designer');
      return { opened: true };
    });
    // An agent's save (MCP wpf_save): VS Code saves its buffers of the XAML and the code-behind, so its tabs are clean.
    rpc.onRequest('host/saveFiles', async p => {
      const paths = Array.isArray((p as { paths?: unknown }).paths) ? (p as { paths: unknown[] }).paths : [];
      // The designer's last edits reach this buffer first.
      for (let wait = 0; !this.inSync && wait < 30; wait++) await new Promise(r => setTimeout(r, 100));
      const saved: string[] = [];
      for (const path of paths) {
        let uri: vscode.Uri;
        try {
          uri = workspaceFile(path);
        } catch {
          continue;
        }
        const open = vscode.workspace.textDocuments.find(d => d.uri.scheme === 'file' && isSameFile(uri.fsPath, d.uri.fsPath));
        if (open?.isDirty && await open.save()) saved.push(uri.fsPath);
      }
      return { saved };
    });
    this.dirty = document.isDirty;
    this.subscriptions.push(vscode.workspace.onDidChangeTextDocument(e => {
      if (e.document !== document) return;
      const wasDirty = this.dirty;
      this.dirty = document.isDirty;
      if (e.contentChanges.length > 0) {
        if (this.applying === 0) this.bufferChanged();
      } else if (wasDirty && !document.isDirty && Date.now() - this.savedAt > SAVE_WINDOW_MS) {
        // Clean again without a change of text: a revert to the same text, or a save, whose onDidSaveTextDocument
        // follows the dirty change and cancels this (onWillSaveTextDocument is not used: not every save runs it).
        clearTimeout(this.revertTimer);
        this.revertTimer = setTimeout(() => this.reverted(), SAVE_WINDOW_MS);
      }
    }));
    this.subscriptions.push(vscode.workspace.onDidSaveTextDocument(d => {
      if (d !== document) return;
      this.savedAt = Date.now();
      clearTimeout(this.revertTimer);
      this.revertTimer = undefined;
    }));
  }

  private dirty: boolean;
  private savedAt = 0;
  private revertTimer: NodeJS.Timeout | undefined;

  // File: Revert File to the text the server already has (the buffer is clean again, and its text did not change):
  // nothing would be sent, yet the split view's pane can show typing that did not parse and never reached the buffer.
  // The buffer goes to the server anyway, which tells its other clients to read the text again.
  private reverted(): void {
    this.revertTimer = undefined;
    if (!this.document.isDirty && this.document.getText() === this.agreed) this.enqueue(() => this.send(true, true));
  }

  /** Attaches to the document and sends the buffer, which can differ from the file the server read. */
  async start(): Promise<void> {
    await this.rpc.request('document/attach', { documentId: this.documentId });
    await this.send();
  }

  dispose(): void {
    clearTimeout(this.timer);
    clearTimeout(this.revertTimer);
    for (const s of this.subscriptions) s.dispose();
    this.onDidSync.dispose();
  }

  // Typing sends the buffer once it pauses (150 ms); undo, redo and other single changes go at the same pace.
  private bufferChanged(): void {
    clearTimeout(this.timer);
    this.timer = setTimeout(() => this.enqueue(() => this.send()), 150);
  }

  private enqueue(work: () => Promise<void>): void {
    this.queue = this.queue.then(work).catch(e => console.error('WPF NT Designer: sync failed', e));
  }

  // host/editFile: the other file's edit and this document's, in one WorkspaceEdit (one undo step); nothing when either
  // buffer is no longer the text the server computed the edit against (the buffer is then sent, so the server's copy of
  // the document goes back to it).
  private async editFile(p: EditFileParams): Promise<{ applied: boolean; message?: string; documentText?: string }> {
    const uri = workspaceFile(p.path);
    const other = vscode.workspace.textDocuments.find(d => d.uri.scheme === 'file' && isSameFile(p.path, d.uri.fsPath)) ?? await vscode.workspace.openTextDocument(uri);
    const before = other.getText();
    const own = p.documentId === this.documentId && p.documentEdits?.length ? p.documentEdits : undefined;
    // The buffer goes to the server after this answer: the server holds its request gate until then, so waiting for
    // document/update here would wait for ever.
    const refuse = (message: string) => {
      if (own) this.enqueue(() => this.send(true));
      return { applied: false, message };
    };
    if (textHash(before) !== p.baseHash) return refuse(`${basename(p.path)} changed in the editor meanwhile; try again.`);
    // The document's edit applies to the buffer as it is when the server computed it against this buffer (a retry after
    // a refusal, Phase 16h), else to the agreed text when the buffer has not moved on.
    const buffer = this.document.getText();
    const base = own === undefined ? undefined
      : p.documentBaseHash !== undefined && textHash(buffer) === p.documentBaseHash ? buffer
        : buffer === this.agreed && (p.documentBaseHash === undefined || textHash(this.agreed) === p.documentBaseHash) ? this.agreed
          : undefined;
    if (own && base === undefined) {
      const message = `${basename(this.document.uri.fsPath)} changed in the editor meanwhile; try again.`;
      if (buffer === this.agreed) return refuse(message);
      // Typed meanwhile (Phase 16h): the buffer goes back with the refusal and is agreed on; the server re-applies
      // its edit on it and asks again, or takes it. It is not sent: the server has it.
      this.agreed = buffer;
      return { applied: false, message, documentText: buffer };
    }

    const edit = new vscode.WorkspaceEdit();
    const otherChange = diff(before, applyEdits(before, p.edits));
    edit.replace(other.uri, new vscode.Range(positionAt(before, otherChange.start), positionAt(before, otherChange.start + otherChange.length)), otherChange.newText);
    const next = own && base !== undefined ? applyEdits(base, own) : undefined;
    if (next !== undefined && base !== undefined) {
      const change = diff(base, next);
      edit.replace(this.document.uri, new vscode.Range(positionAt(base, change.start), positionAt(base, change.start + change.length)), change.newText);
    }

    // Only an edit of this document is the designer's own change of it; typing in it meanwhile is the user's.
    if (next !== undefined) this.applying++;
    let ok: boolean;
    try {
      ok = await vscode.workspace.applyEdit(edit);
    } finally {
      if (next !== undefined) this.applying--;
    }

    if (!ok) return refuse('VS Code did not apply the edit.');
    if (next !== undefined && this.document.getText() === next) this.agreed = next;
    this.typedWhileApplying();
    this.onDidSync.fire('applied');
    return { applied: true };
  }

  // Changes of the buffer while a designer edit was being applied are not told apart from it by the change event: when
  // none is being applied any more and the buffer is not the agreed text, it goes to the server (buffer wins).
  private typedWhileApplying(): void {
    if (this.applying === 0 && this.document.getText() !== this.agreed) this.bufferChanged();
  }

  /** Runs before each document/update is sent, after its text was read (tests only: an edit landing meanwhile). */
  beforeUpdate: (() => Promise<void>) | undefined;

  // Sends the buffer. After the first sync it names the text it was computed against (the agreed one, Phase 16g): when
  // a designer edit reached the server first, the server refuses it with its text, this agrees on that and, if the
  // buffer differs, sends the buffer again against it (the buffer wins, without undoing the designer edit by accident).
  //
  // A refresh (after a revert to the agreed text, which the server should have) is not the buffer moving on: refused as
  // stale, a designer edit reached the server first and its document/sourceChanged, on the agreed text, is on its way.
  // The agreed text stays and nothing is sent again, so that edit applies to the buffer instead of being overwritten.
  private async send(force = false, refresh = false): Promise<void> {
    const text = this.document.getText();
    if (text === this.agreed && this.sentOnce && !force) return;
    if (refresh && text !== this.agreed) {
      // The buffer moved on since the revert: an ordinary send.
      await this.send();
      return;
    }
    const baseHash = this.sentOnce ? textHash(this.agreed) : undefined;
    this.sentOnce = true;
    clearTimeout(this.timer);
    await this.beforeUpdate?.();
    const result = await this.rpc.request<UpdateResult | undefined>('document/update', { documentId: this.documentId, text, ...(baseHash ? { baseHash } : {}) });
    if (result?.stale && typeof result.text === 'string') {
      if (refresh) {
        this.onDidSync.fire('sent');
        return;
      }

      this.agreed = result.text;
      if (this.document.getText() !== result.text) this.enqueue(() => this.send(true));
      else this.onDidSync.fire('sent');
      return;
    }

    this.agreed = text;
    this.onDidSync.fire('sent');
    if (result?.rebased && typeof result.text === 'string') await this.takeRebased(text, result.text);
  }

  // The server re-applied designer edits this buffer did not have on the text it sent (Phase 16h): they go into
  // the buffer as a designer edit when the buffer is still that text; a buffer that has them already is agreed on; one
  // that moved on again is sent against the text it sent (the server rebases again).
  private async takeRebased(sent: string, rebased: string): Promise<void> {
    switch (rebasedAction(this.document.getText(), sent, rebased)) {
      case 'agree':
        this.agreed = rebased;
        return;
      case 'apply':
        await this.applyServerEdits([diff(sent, rebased)], textHash(sent));
        return;
      case 'send':
        await this.send();
    }
  }

  private async applyServerEdits(edits: readonly TextEdit[], baseHash?: string): Promise<void> {
    if (this.document.getText() !== this.agreed) {
      // The buffer changed since the server last saw it: the buffer wins.
      await this.send();
      return;
    }

    if (baseHash !== undefined && textHash(this.agreed) !== baseHash) {
      // The server's text is not the one this buffer agreed on (Phase 16g): the edits would land at wrong offsets, so
      // the buffer goes to the server instead.
      await this.send(true);
      return;
    }

    // One replacement covering what changed, with offsets in the text the buffer has now.
    const next = applyEdits(this.agreed, edits);
    const change = diff(this.agreed, next);
    const edit = new vscode.WorkspaceEdit();
    edit.replace(this.document.uri, new vscode.Range(positionAt(this.agreed, change.start), positionAt(this.agreed, change.start + change.length)), change.newText);

    this.applying++;
    try {
      await vscode.workspace.applyEdit(edit);
    } finally {
      this.applying--;
    }

    if (this.document.getText() === next) {
      this.agreed = next;
      this.onDidSync.fire('applied');
      this.typedWhileApplying();
    } else if (this.applying === 0) {
      await this.send();
    } else {
      this.typedWhileApplying();
    }
  }
}

/** What `document/update` answers (Phase 16g, 16h). */
interface UpdateResult {
  stale?: boolean;
  rebased?: boolean;
  dropped?: boolean;
  text?: string;
}

/**
 * What a host does with a rebased `document/update` answer (Phase 16h): `agree` when the buffer already is the
 * rebased text, `apply` the difference when it still is the text sent, else `send` the buffer again against the text
 * sent (never against the rebased text, which the buffer lacks).
 */
export function rebasedAction(buffer: string, sent: string, rebased: string): 'agree' | 'apply' | 'send' {
  if (buffer === rebased) return 'agree';
  return buffer === sent ? 'apply' : 'send';
}

/** The smallest single replacement that turns one text into another (common prefix and suffix kept). */
export function diff(before: string, after: string): TextEdit {
  let start = 0;
  const max = Math.min(before.length, after.length);
  while (start < max && before.charCodeAt(start) === after.charCodeAt(start)) start++;
  let end = 0;
  while (end < max - start && before.charCodeAt(before.length - 1 - end) === after.charCodeAt(after.length - 1 - end)) end++;
  return { start, length: before.length - start - end, newText: after.slice(start, after.length - end) };
}

/** The position of an offset in a text (lines split at \n; a \r before it stays on the line). */
export function positionAt(text: string, offset: number): vscode.Position {
  let line = 0;
  let lineStart = 0;
  for (let i = text.indexOf('\n'); i !== -1 && i < offset; i = text.indexOf('\n', i + 1)) {
    line++;
    lineStart = i + 1;
  }

  return new vscode.Position(line, offset - lineStart);
}
