// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import * as assert from 'node:assert/strict';
import { readFileSync, realpathSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import * as vscode from 'vscode';
import type { Designer } from '../../src/designer';
import type { TestApi } from '../../src/extension';
import { RpcClient } from '../../src/rpc';
import { DevTools } from './devtools';
import { snapArguments, snapSettings } from '../../src/snapping';
import { textHash } from '../../src/sync';

// Phase 10 done-when: the extension opens a XAML file in the designer; designer edits reach the VS Code buffer (undo,
// dirty state, save), buffer changes reach the designer, and the panels attach to the document.

async function until<T>(what: string, condition: () => T | undefined | false | Promise<T | undefined | false>, timeoutMs = 45_000): Promise<T> {
  const end = Date.now() + timeoutMs;
  for (;;) {
    const value = await condition();
    if (value) return value;
    if (Date.now() > end) throw new Error(`Timed out waiting for ${what}.`);
    await new Promise(r => setTimeout(r, 100));
  }
}

/** The designer page's document inside a webview's DevTools target. */
const CONTENT = `document.getElementById('active-frame')?.contentDocument`;

interface Property {
  name: string;
  displayValue?: string;
}

describe('WPF NT Designer for VS Code', () => {
  let api: TestApi;
  let file: vscode.Uri;
  let designer: Designer;
  let probe: RpcClient;

  // The value of a property as the server sees it, read through a client of the test's own.
  async function serverValue(componentId: string, name: string): Promise<string | undefined> {
    const result = await probe.request<{ properties: Property[] }>('property/list', { documentId: designer.documentId, componentIds: [componentId] });
    return result.properties.find(p => p.name === name)?.displayValue;
  }

  // The designer's webview frame (not a panel's), and the VS Code window that routes its keys (Phase 16f's harness).
  async function designerFrame(): Promise<{ page: DevTools; frame: DevTools }> {
    const port = Number(process.env.WPFNT_TEST_DEBUG_PORT);
    assert.ok(port > 0, 'runTest.ts starts VS Code with a DevTools port');
    await vscode.commands.executeCommand('vscode.openWith', file, 'wpfnt.designer');
    await until('the designer to be active', () => api.designers.active === designer);
    const page = await DevTools.connect((await DevTools.targets(port)).find(t => t.type === 'page' && t.webSocketDebuggerUrl)!);
    for (const target of (await DevTools.targets(port)).filter(t => t.url.startsWith('vscode-webview://') && t.webSocketDebuggerUrl)) {
      const candidate = await DevTools.connect(target);
      // Its document's id on its server (another project's designer has a server of its own, with its own token, whose ids
      // can be the same).
      const ours = await candidate.evaluate<boolean>(`(() => { const d = ${CONTENT}; return !!d && !!d.getElementById('xaml-text') && d.body.dataset.documentId === '${designer.documentId}' && !d.body.dataset.panel && JSON.parse(d.getElementById('designer-host')?.textContent ?? '{}').token === '${designer.server.token}'; })()`).catch(() => false);
      if (ours) return { page, frame: candidate };
      candidate.close();
    }

    page.close();
    throw new Error('the designer webview is not a DevTools target');
  }

  before(async () => {
    const extension = vscode.extensions.getExtension<TestApi>('icetea.wpfnt-designer');
    assert.ok(extension, 'the extension is installed');
    file = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, 'View.xaml');
    await vscode.commands.executeCommand('vscode.openWith', file, 'wpfnt.designer');
    api = (await extension.activate())!;
    assert.ok(api, 'the extension exports its test API in test mode');
    designer = await until('the designer to open the document', () => api.designers.all.find(d => d.documentId !== undefined && d.sync !== undefined) ?? (api.designers.all[0]?.error ? Promise.reject(new Error(api.designers.all[0].error)) : undefined), 90_000);
    probe = await RpcClient.connect(designer.server.port, designer.server.token);
    await probe.request('document/attach', { documentId: designer.documentId });
  });

  after(() => {
    probe?.close();
  });

  it('opens a XAML file in the designer webview, connected to its own server', async () => {
    assert.equal(designer.document.uri.fsPath, file.fsPath);
    assert.ok(designer.server.port > 0);
    if (!process.env.WPFNT_DESIGNER_SERVER) {
      // Testing the package: the server bundled in the extension is the one running.
      assert.ok(api.serverPath.startsWith(vscode.extensions.getExtension('icetea.wpfnt-designer')!.extensionPath), api.serverPath);
    }
    assert.equal(designer.error, undefined);
    const outline = await probe.request<{ nodes: { typeName: string }[] }>('document/outline', { documentId: designer.documentId });
    assert.deepEqual(outline.nodes.map(n => n.typeName), ['UserControl', 'Canvas', 'Button']);
  });

  it('paints the designer\'s frames through the frame decoding worker under the webview\'s content security policy (Phase 16i)', async () => {
    // The client reports which path decoded its first full frame; 'main' would mean the policy blocked the worker.
    const decoder = await until('the first full frame to be painted', () => designer.firstFrameDecoder);
    assert.equal(decoder, 'worker');
  });

  it('applies a designer edit to the buffer, which becomes dirty, and VS Code undo reaches the designer', async () => {
    const applied = new Promise(resolve => designer.sync!.onDidSync.event(kind => kind === 'applied' && resolve(kind)));
    await probe.request('property/set', { documentId: designer.documentId, componentIds: ['e2'], name: 'Content', text: 'Apply' });
    await applied;
    assert.match(designer.document.getText(), /Content="Apply"/);
    assert.equal(designer.document.isDirty, true);

    // VS Code's undo on the buffer (the designer's own Ctrl+Z is left to VS Code in this host).
    await vscode.window.showTextDocument(designer.document, { preview: false });
    await vscode.commands.executeCommand('undo');
    assert.match(designer.document.getText(), /Content="OK"/);
    await until('the server to see the undo', async () => (await serverValue('e2', 'Content')) === 'OK');
  });

  it('sends changes typed in the buffer to the designer', async () => {
    const text = designer.document.getText();
    const start = text.indexOf('Width="80"');
    const edit = new vscode.WorkspaceEdit();
    edit.replace(designer.document.uri, new vscode.Range(designer.document.positionAt(start), designer.document.positionAt(start + 'Width="80"'.length)), 'Width="96"');
    assert.ok(await vscode.workspace.applyEdit(edit));
    await until('the server to see the typed width', async () => (await serverValue('e2', 'Width')) === '96');
  });

  it('moves the caret of a visible text editor to the element selected in the designer', async () => {
    const editor = await vscode.window.showTextDocument(designer.document, { viewColumn: vscode.ViewColumn.Beside, preview: false });
    editor.selection = new vscode.Selection(0, 0, 0, 0);
    // A selection the server already has sends nothing, so the Button is selected from another selection (the Canvas).
    await probe.request('selection/set', { documentId: designer.documentId, componentIds: ['e1'] });
    await new Promise(r => setTimeout(r, 300));
    editor.selection = new vscode.Selection(0, 0, 0, 0);
    await probe.request('selection/set', { documentId: designer.documentId, componentIds: ['e2'] });
    try {
      const tag = designer.document.positionAt(designer.document.getText().indexOf('<Button'));
      await until('the caret at the Button', () => (editor.selection.active.isEqual(tag) ? true : undefined)).catch(async e => {
        const nodes = (await probe.request<{ nodes: { componentId: string; sourceStart?: number }[] }>('document/outline', { documentId: designer.documentId })).nodes;
        const visible = vscode.window.visibleTextEditors.filter(v => v.document === designer.document).length;
        throw new Error(`${e.message} Caret: ${editor.selection.active.line}:${editor.selection.active.character}, tag ${tag.line}:${tag.character}, in sync ${designer.sync?.inSync}, visible editors ${visible}, e2 at ${nodes.find(n => n.componentId === 'e2')?.sourceStart}, Button at ${designer.document.getText().indexOf('<Button')}`);
      });
    } finally {
      await vscode.window.showTextDocument(editor.document, editor.viewColumn);
      await vscode.commands.executeCommand('workbench.action.closeActiveEditor');
    }
  });

  it('gives the XAML editor the designer\'s element tree as symbols', async () => {
    const symbols = await until('the symbols', async () => {
      const found = await vscode.commands.executeCommand<vscode.DocumentSymbol[] | undefined>('vscode.executeDocumentSymbolProvider', designer.document.uri);
      return found?.length ? found : undefined;
    }).catch(e => {
      const states = api.designers.all.filter(d => d.document === designer.document).map(d => `id ${d.documentId} open ${d.rpc?.isOpen} sync ${d.sync?.inSync}`);
      throw new Error(`${(e as Error).message} Designers of the file: ${states.join('; ')}`);
    });
    const root = symbols[0]!;
    assert.equal(root.name, 'UserControl');
    const canvas = root.children.find(c => c.name === 'root')!;
    assert.equal(canvas.detail, 'Canvas');
    const button = canvas.children.find(c => c.name === 'ok')!;
    assert.equal(button.detail, 'Button');
    assert.equal(button.range.start.line, designer.document.positionAt(designer.document.getText().indexOf('<Button')).line);
  });

  it('completes XAML for the split view\'s pane against the VS Code buffer (Phase 16f)', async () => {
    interface Completion { items: { kind: string; label: string; insertText: string }[]; replaceStart: number; replaceLength: number }
    // Half-typed XAML (the pane sends its text): elements after <.
    const buffer = designer.document.getText();
    const typed = buffer.replace('</Canvas>', '<Bu\n    </Canvas>');
    const offset = typed.lastIndexOf('<Bu') + 3; // the typed one, not <Button
    const elements = await probe.request<Completion>('xaml/complete', { documentId: designer.documentId, offset, text: typed });
    assert.ok(elements.items.some(i => i.kind === 'element' && i.label === 'Button'));
    assert.deepEqual([elements.replaceStart, elements.replaceLength], [offset - 2, 2]);

    // The document's own text (the buffer as synced): attributes of the Button and the Canvas's attached properties.
    const inTag = buffer.indexOf('<Button ') + '<Button '.length;
    const attributes = await probe.request<Completion>('xaml/complete', { documentId: designer.documentId, offset: inTag });
    assert.deepEqual(attributes.items.filter(i => i.kind === 'attachedProperty').map(i => i.label), ['Canvas.Bottom', 'Canvas.Right', 'Panel.ZIndex']);
    assert.ok(attributes.items.some(i => i.label === 'Click' && i.kind === 'event'));
  });

  it('undoes typing in the split view\'s pane once with Ctrl+Z pressed in the webview, never again in the buffer (Phase 16f)', async () => {
    const { page, frame } = await designerFrame();
    try {
      const value = (): Promise<string> => frame!.evaluate<string>(`${CONTENT}.getElementById('xaml-text').value`);
      const caretAfter = (marker: string): Promise<void> => frame!.evaluate(`(() => { const d = ${CONTENT}; const t = d.getElementById('xaml-text'); t.focus(); const at = t.value.indexOf(${JSON.stringify(marker)}) + ${marker.length}; t.setSelectionRange(at, at); })()`);
      await frame.evaluate(`(() => { const d = ${CONTENT}; if (d.getElementById('xaml-pane').hidden) d.getElementById('tb-split').click(); })()`);
      await until('the pane to show the text', async () => (await value()).includes('x:Name="root"'));
      const original = designer.document.getText();

      // Two edits in the pane, more than a second apart (two steps), each reaching the buffer.
      await caretAfter('x:Name="root');
      await page.send('Input.insertText', { text: 'X' });
      await until('the first edit in the buffer', () => designer.document.getText().includes('x:Name="rootX"'));
      await new Promise(r => setTimeout(r, 1200));
      await caretAfter('x:Name="ok');
      await page.send('Input.insertText', { text: 'Y' });
      await until('the second edit in the buffer', () => designer.document.getText().includes('x:Name="okY"'));

      // Ctrl+Z, pressed as a user does (VS Code sees the key too): the second edit goes, once, in the pane and the buffer.
      await page.ctrlKey('z', 'KeyZ', 90);
      await until('the undo in the buffer', () => !designer.document.getText().includes('x:Name="okY"'));
      await new Promise(r => setTimeout(r, 1500));
      assert.match(await value(), /x:Name="rootX"/);
      assert.doesNotMatch(await value(), /x:Name="okY"/);
      assert.match(designer.document.getText(), /x:Name="rootX"/, 'one undo, not two');
      assert.doesNotMatch(designer.document.getText(), /x:Name="okY"/);

      // The second Ctrl+Z takes the first edit back: the buffer is as before.
      await page.ctrlKey('z', 'KeyZ', 90);
      await until('the buffer as before', () => designer.document.getText() === original);
      await new Promise(r => setTimeout(r, 1000));
      assert.equal(designer.document.getText(), original);
    } finally {
      frame.close();
      page.close();
    }
  });

  it('undoes a designer edit once with Ctrl+Z pressed on the design surface in the webview (Phase 16j)', async () => {
    const { page, frame } = await designerFrame();
    try {
      const original = designer.document.getText();
      // Two designer edits, each its own step in the buffer's undo history.
      for (const text of ['First', 'Second']) {
        await probe.request('property/set', { documentId: designer.documentId, componentIds: ['e2'], name: 'Content', text });
        await until(`the edit "${text}" in the buffer`, () => designer.document.getText().includes(`Content="${text}"`));
        await new Promise(r => setTimeout(r, 1200));
      }

      // Focus on the design surface (the page, not the XAML pane's text): the frame keeps the focus, no text box has it.
      const active = await frame.evaluate<string>(`(() => { const d = ${CONTENT}; d.getElementById('xaml-text').focus(); d.activeElement.blur(); return d.hasFocus() ? d.activeElement.tagName : 'no focus'; })()`);
      assert.equal(active, 'BODY');
      // The page sees the key and leaves it alone (read after the designer's own listener on the document, before the
      // webview's script on the window takes it to VS Code), so it is the webview's key, not one the workbench had.
      await frame.evaluate(`(() => { const d = ${CONTENT}; window.seenKeys = []; d.addEventListener('keydown', e => window.seenKeys.push({ key: e.key, ctrl: e.ctrlKey || e.metaKey, prevented: e.defaultPrevented })); })()`);

      // Ctrl+Z, pressed as a user does: the second edit goes, once, in the buffer and on the server.
      await page.ctrlKey('z', 'KeyZ', 90);
      await until('the undo in the buffer', () => designer.document.getText().includes('Content="First"'));
      assert.deepEqual(await frame.evaluate('window.seenKeys'), [{ key: 'z', ctrl: true, prevented: false }]);
      await new Promise(r => setTimeout(r, 1500));
      assert.match(designer.document.getText(), /Content="First"/, 'one undo, not two');
      await until('the server to see the undo', async () => (await serverValue('e2', 'Content')) === 'First');

      // The second Ctrl+Z takes the first edit back.
      await page.ctrlKey('z', 'KeyZ', 90);
      await until('the buffer as before', () => designer.document.getText() === original);
      await until('the server to see the second undo', async () => !['First', 'Second'].includes((await serverValue('e2', 'Content')) ?? ''));
    } finally {
      frame.close();
      page.close();
    }
  });

  it('lays VS Code\'s theme colours over the designer\'s tokens, keeping contrast (Phase 16j)', async () => {
    const { page, frame } = await designerFrame();
    const workbench = vscode.workspace.getConfiguration('workbench');
    const token = (name: string): Promise<string> => frame.evaluate<string>(`getComputedStyle(${CONTENT}.documentElement).getPropertyValue('${name}').trim()`);
    try {
      // A distinctive editor background, readable text and selection: the page's tokens take them.
      await workbench.update('colorCustomizations', { 'editor.background': '#123456', 'editor.foreground': '#e0e8f0', 'focusBorder': '#7fd4ff', 'list.activeSelectionBackground': '#204060', 'list.activeSelectionForeground': '#ffffff' }, vscode.ConfigurationTarget.Global);
      await until('the page to take the editor background', async () => (await token('--background')) === '#123456');
      assert.equal(await token('--workspace'), '#123456');
      assert.equal(await token('--foreground'), '#e0e8f0');
      assert.equal(await token('--glyph'), '#7fd4ff');
      assert.equal(await token('--selected-background'), '#204060');
      assert.equal(await token('--selected-foreground'), '#ffffff');

      // Text below 4.5:1 on that background: the page keeps its own (dark theme) foreground.
      await workbench.update('colorCustomizations', { 'editor.background': '#123457', 'editor.foreground': '#1a3a5a' }, vscode.ConfigurationTarget.Global);
      await until('the page to take the new background', async () => (await token('--background')) === '#123457');
      assert.equal(await token('--foreground'), '#f1f1f1');
    } finally {
      await workbench.update('colorCustomizations', undefined, vscode.ConfigurationTarget.Global);
      frame.close();
      page.close();
    }
  });

  it('saves through VS Code', async () => {
    const applied = new Promise(resolve => designer.sync!.onDidSync.event(kind => kind === 'applied' && resolve(kind)));
    await probe.request('property/set', { documentId: designer.documentId, componentIds: ['e2'], name: 'Content', text: 'Saved' });
    await applied;
    assert.ok(await designer.document.save());
    const saved = readFileSync(file.fsPath, 'utf8');
    assert.match(saved, /Width="96"/);
    assert.match(saved, /Content="Saved"/);
    assert.equal(designer.document.isDirty, false);
  });

  it('shows the properties, outline, toolbox and data views attached to the active designer', async () => {
    await vscode.commands.executeCommand('vscode.openWith', file, 'wpfnt.designer');
    await until('the designer to be active', () => api.designers.active === designer);
    await vscode.commands.executeCommand('workbench.view.extension.wpfntDesigner');
    // Data since Phase 16s too: its page now shows one tab of the designer page's side panel.
    for (const kind of ['properties', 'outline', 'toolbox', 'data'] as const) {
      await vscode.commands.executeCommand(`wpfntDesigner.${kind}.focus`);
      await until(`the ${kind} view to attach`, () => api.panels.get(kind)!.attached === designer.documentId);
    }
  });

  it('opens Choose Toolbox Items in the toolbox view from its title menu command (Phase 16o)', async () => {
    await vscode.commands.executeCommand('wpfntDesigner.toolbox.focus');
    const toolbox = api.panels.get('toolbox')!;
    await until('the toolbox view to attach', () => toolbox.attached === designer.documentId);
    await vscode.commands.executeCommand('wpfnt.designer.chooseToolboxItems');
    // The page asked the server (toolbox/choose) and opened the dialog with WPF NT's controls.
    const listed = await until('the dialog to open', () => toolbox.chooseItemsListed);
    assert.ok(listed > 50, `${listed} controls`);

    // The server keeps the choice in the tests' own settings folder (WPFNT_DESIGNER_SETTINGS_DIR), never the user's.
    const settings = process.env.WPFNT_DESIGNER_SETTINGS_DIR;
    assert.ok(settings, 'runTest passes a settings folder');
    const client = await RpcClient.connect(designer.server.port, designer.server.token);
    try {
      await client.request('document/attach', { documentId: designer.documentId });
      type Choices = { controls: { id: string; chosen: boolean }[] };
      // Every WPF NT control the toolbox offers is listed by default (WPF NT hides the others, AccessText with
      // [ToolboxItem(false)]): Choose Items takes one out, and puts it back.
      const before = await client.request<Choices>('toolbox/choose', { documentId: designer.documentId });
      assert.equal(before.controls.find(c => c.id === 'wpf:Button')?.chosen, true);
      assert.equal(before.controls.find(c => c.id === 'wpf:AccessText'), undefined);
      await client.request('toolbox/choose', { documentId: designer.documentId, remove: ['wpf:Button'] });
      assert.match(readFileSync(join(settings, 'toolbox.json'), 'utf8'), /wpf:Button/);
      const removed = await client.request<Choices>('toolbox/choose', { documentId: designer.documentId });
      assert.equal(removed.controls.find(c => c.id === 'wpf:Button')?.chosen, false);
      await client.request('toolbox/choose', { documentId: designer.documentId, add: ['wpf:Button'] });
      assert.doesNotMatch(readFileSync(join(settings, 'toolbox.json'), 'utf8'), /wpf:Button/);
    } finally {
      client.close();
    }
  });

  it('writes the outline\'s eye and padlock into the buffer, with the namespaces, and the server honours the lock (Phase 16m)', async () => {
    const applied = new Promise(resolve => designer.sync!.onDidSync.event(kind => kind === 'applied' && resolve(kind)));
    await probe.request('component/setDesignFlags', { documentId: designer.documentId, componentIds: ['e2'], isHidden: true, isLocked: true });
    await applied;
    const text = designer.document.getText();
    // Declared beside the other namespaces, one per line as they are (where Visual Studio puts them).
    assert.match(text, /\n\s+xmlns:x="http:\/\/schemas\.microsoft\.com\/winfx\/2006\/xaml"\n\s+xmlns:d="http:\/\/schemas\.microsoft\.com\/expression\/blend\/2008"\n\s+xmlns:mc="http:\/\/schemas\.openxmlformats\.org\/markup-compatibility\/2006"\n\s+mc:Ignorable="d"\n\s+Width="400" Height="300">/);
    assert.match(text, /<Button x:Name="ok" [^>]* d:IsHidden="True" d:IsLocked="True"\/>/);
    const outline = await probe.request<{ nodes: { componentId: string; isHidden?: boolean; isLocked?: boolean }[] }>('document/outline', { documentId: designer.documentId });
    const button = outline.nodes.find(n => n.componentId === 'e2')!;
    assert.deepEqual([button.isHidden, button.isLocked], [true, true]);
    await assert.rejects(probe.request('component/delete', { documentId: designer.documentId, componentIds: ['e2'] }), /locked/);

    // VS Code's undo takes both away again, in one step; the server sees the button unlocked.
    await vscode.window.showTextDocument(designer.document, { preview: false });
    await vscode.commands.executeCommand('undo');
    assert.doesNotMatch(designer.document.getText(), /d:Is|xmlns:d=/);
    await until('the server to see the button unlocked', async () =>
      (await probe.request<{ nodes: { componentId: string; isLocked?: boolean }[] }>('document/outline', { documentId: designer.documentId })).nodes.find(n => n.componentId === 'e2')?.isLocked === undefined);
  });

  it('writes a design-time value into the buffer as d:Name, with the namespaces (Phase 16p)', async () => {
    const applied = new Promise(resolve => designer.sync!.onDidSync.event(kind => kind === 'applied' && resolve(kind)));
    await probe.request('property/set', { documentId: designer.documentId, componentIds: ['e2'], name: 'Content', text: 'Sample', designTime: true });
    await applied;
    const text = designer.document.getText();
    // Declared beside the other namespaces, one per line as they are (where Visual Studio puts them).
    assert.match(text, /\n\s+xmlns:x="http:\/\/schemas\.microsoft\.com\/winfx\/2006\/xaml"\n\s+xmlns:d="http:\/\/schemas\.microsoft\.com\/expression\/blend\/2008"\n\s+xmlns:mc="http:\/\/schemas\.openxmlformats\.org\/markup-compatibility\/2006"\n\s+mc:Ignorable="d"\n\s+Width="400" Height="300">/);
    assert.match(text, /<Button x:Name="ok" [^>]* d:Content="Sample"\/>/);
    const properties = await probe.request<{ properties: (Property & { designTimeValue?: string })[] }>('property/list', { documentId: designer.documentId, componentIds: ['e2'] });
    assert.equal(properties.properties.find(p => p.name === 'Content')?.designTimeValue, 'Sample');

    await vscode.window.showTextDocument(designer.document, { preview: false });
    await vscode.commands.executeCommand('undo');
    assert.doesNotMatch(designer.document.getText(), /d:Content|xmlns:d=/);
    await until('the server to see the design-time value gone', async () =>
      (await probe.request<{ properties: (Property & { designTimeValue?: string })[] }>('property/list', { documentId: designer.documentId, componentIds: ['e2'] })).properties.find(p => p.name === 'Content')?.designTimeValue === undefined);
  });

  it('reloads the designer from its command, and the buffer stays in sync afterwards (Phase 16p)', async () => {
    await vscode.commands.executeCommand('vscode.openWith', file, 'wpfnt.designer');
    await until('the designer to be active', () => api.designers.active === designer);
    assert.equal(await vscode.commands.executeCommand<boolean>('wpfnt.designer.reload'), true);
    assert.equal(designer.error, undefined);

    // The document is still open on the server, in the restarted surface host, and typing still reaches it.
    const outline = await probe.request<{ nodes: { typeName: string }[] }>('document/outline', { documentId: designer.documentId });
    assert.deepEqual(outline.nodes.map(n => n.typeName), ['UserControl', 'Canvas', 'Button']);
    const text = designer.document.getText();
    const start = text.indexOf('Width="96"');
    assert.ok(start > 0);
    const edit = new vscode.WorkspaceEdit();
    edit.replace(designer.document.uri, new vscode.Range(designer.document.positionAt(start), designer.document.positionAt(start + 'Width="96"'.length)), 'Width="90"');
    assert.ok(await vscode.workspace.applyEdit(edit));
    await until('the server to see the typed width after the reload', async () => (await serverValue('e2', 'Width')) === '90');

    // The artboard menu's settings are the server's, in the tests' own settings folder (designer.json).
    const settings = process.env.WPFNT_DESIGNER_SETTINGS_DIR;
    assert.ok(settings, 'runTest passes a settings folder');
    await probe.request('artboard/setPreferences', { artboardBackground: 'checkerboard' });
    assert.match(readFileSync(join(settings, 'designer.json'), 'utf8'), /"artboardBackground": "checkerboard"/);
    const read = await probe.request<{ artboardBackground: string; hasProject: boolean }>('artboard/preferences', {});
    assert.deepEqual([read.artboardBackground, read.hasProject], ['checkerboard', false]);
    await probe.request('artboard/setPreferences', { artboardBackground: 'plain' });
  });

  it('opens a problem\'s location from the designer page at its line and column', async () => {
    const editor = await api.revealSource(file.fsPath, 3, 5);
    assert.ok(editor);
    assert.equal(editor.document.uri.fsPath, file.fsPath);
    assert.equal(editor.selection.active.line, 2);
    assert.equal(editor.selection.active.character, 4);
    // A path that is not a file opens nothing.
    assert.equal(await api.revealSource(file.fsPath + '.missing', 1), undefined);
  });

  it('shows a load error in the "WPF NT Designer" output channel through the server\'s log, without the file\'s text (Phase 16r)', async () => {
    const secret = 'SECRET-SENTINEL-16r';
    const broken = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, 'Broken.xaml');
    await vscode.workspace.fs.writeFile(broken, Buffer.from(`<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">\n  <Button Content="${secret}"\n</Grid>\n`));
    await vscode.commands.executeCommand('vscode.openWith', broken, 'wpfnt.designer');
    // A log/entry line (the server's console log uses another format: "warn: Category[id] ...").
    const line = await until('the load error in the output channel', () => api.logLines.find(l => l.startsWith('[warning] ') && l.includes(`${broken.fsPath}(3,1): load error xaml-syntax`)));
    assert.match(line, /^\[warning\] WpfNT\.Designer\.Server\.Rpc\.DesignerSession: /);
    assert.ok(!api.logLines.some(l => l.includes(secret)), 'no line has the file\'s text');
    // The Problems view shows the error at its line and column, and closing the designer takes it away.
    const problem = await until('the load error in the Problems view', () => vscode.languages.getDiagnostics(broken).find(d => d.source === 'WPF NT Designer'));
    assert.equal(problem.severity, vscode.DiagnosticSeverity.Error);
    assert.equal(problem.code, 'xaml-syntax');
    assert.equal(problem.range.start.line, 2);
    assert.equal(problem.range.start.character, 0);
    await vscode.commands.executeCommand('workbench.action.closeActiveEditor');
    await until('the Problems view to be cleared', () => (vscode.languages.getDiagnostics(broken).some(d => d.source === 'WPF NT Designer') ? undefined : true));
  });

  it('reveals a property\'s attribute from the property grid\'s Go To Source at its line and column (Phase 16n)', async () => {
    // What the designer page does: property/locate, then a reveal message, which the extension opens in the editor.
    const location = await probe.request<{ path: string; line: number; column: number; start: number; length: number }>('property/locate', { documentId: designer.documentId, componentId: 'e2', name: 'Canvas.Left' });
    assert.equal(location.path, file.fsPath);
    const editor = await api.revealSource(location.path, location.line, location.column);
    assert.ok(editor);
    assert.equal(editor.document.uri.fsPath, file.fsPath);
    assert.equal(editor.selection.active.line, location.line - 1);
    assert.equal(editor.selection.active.character, location.column - 1);
    const at = editor.document.offsetAt(editor.selection.active);
    assert.equal(editor.document.getText().slice(at, at + location.length), 'Canvas.Left="20"');
  });

  it('opens another file\'s designer on a template, and enters it again when that designer is open (Phase 15h)', async () => {
    const shapes = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, 'Shapes.xaml');
    // The template's parts of a designer, as its own server lists them.
    async function parts(d: Designer): Promise<string[]> {
      const client = await RpcClient.connect(d.server.port, d.server.token);
      try {
        await client.request('document/attach', { documentId: d.documentId });
        const outline = await client.request<{ nodes: { typeName: string; templateOf?: string }[] }>('document/outline', { documentId: d.documentId });
        return outline.nodes.filter(n => n.templateOf !== undefined).map(n => n.typeName);
      } finally {
        client.close();
      }
    }

    await api.designers.openDesigner(shapes.fsPath, 'Pill');
    const other = await until('the dictionary\'s designer', () => api.designers.all.find(d => d.document.uri.fsPath === shapes.fsPath && d.documentId !== undefined), 90_000);
    await until('the template entered', async () => (await parts(other)).length > 0);
    assert.deepEqual(await parts(other), ['Border', 'ContentPresenter']);

    // Back to the dictionary, then the same request with its designer open: it enters the template again.
    const client = await RpcClient.connect(other.server.port, other.server.token);
    await client.request('document/attach', { documentId: other.documentId });
    await client.request('view/templateScope', { documentId: other.documentId });
    client.close();
    assert.deepEqual(await parts(other), []);
    await api.designers.openDesigner(shapes.fsPath, 'Pill');
    await until('the template entered again', async () => (await parts(other)).length > 0);
    assert.equal(api.designers.all.filter(d => d.document.uri.fsPath === shapes.fsPath).length, 1);
  });

  it('keeps a new handler\'s code-behind edit out of the XAML buffer, which gains only the attribute', async () => {
    const xaml = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, 'Handlers.xaml');
    await vscode.commands.executeCommand('vscode.openWith', xaml, 'wpfnt.designer');
    const other = await until('the Handlers designer', () => api.designers.all.find(d => d.document.uri.fsPath === xaml.fsPath && d.documentId !== undefined && d.sync !== undefined), 90_000);
    const before = other.document.getText();
    const client = await RpcClient.connect(other.server.port, other.server.token);
    try {
      await client.request('document/attach', { documentId: other.documentId });
      await client.request('event/create', { documentId: other.documentId, componentId: 'e2', name: 'Click' });
    } finally {
      client.close();
    }
    await until('the attribute in the buffer', () => /Click="go_Click"/.test(other.document.getText()));
    // Give a misrouted code-behind edit time to arrive, then: the old text plus the attribute, nothing of the C# file.
    await new Promise(r => setTimeout(r, 1000));
    assert.equal(other.document.getText().replace(' Click="go_Click"', ''), before);
    // Phase 16g: the stub is in the code-behind's buffer (opened for it, not saved), no longer written on disk.
    const code = await until('the code-behind buffer', () => vscode.workspace.textDocuments.find(d => d.uri.fsPath === xaml.fsPath + '.cs'));
    assert.match(code.getText(), /void go_Click\(object sender, System\.Windows\.RoutedEventArgs e\)/);
    assert.equal(code.isDirty, true);
    assert.doesNotMatch(readFileSync(xaml.fsPath + '.cs', 'utf8'), /go_Click/);
  });

  it('adds a handler to the open, unsaved code-behind with the attribute, and one VS Code undo reverts both (Phase 16g)', async () => {
    const xaml = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, 'Handlers.xaml');
    const other = await until('the Handlers designer', () => api.designers.all.find(d => d.document.uri.fsPath === xaml.fsPath && d.documentId !== undefined && d.sync !== undefined), 90_000);
    const code = await vscode.workspace.openTextDocument(vscode.Uri.file(xaml.fsPath + '.cs'));
    await vscode.window.showTextDocument(code, { preview: false });
    // Typed and not saved: a method the file on disk does not have.
    const typed = new vscode.WorkspaceEdit();
    const close = code.getText().lastIndexOf('    }\n}');
    typed.insert(code.uri, code.positionAt(close), '        private void Typed() { }\n');
    assert.ok(await vscode.workspace.applyEdit(typed));
    const codeBefore = code.getText();
    const xamlBefore = other.document.getText();
    assert.equal(code.isDirty, true);

    const client = await RpcClient.connect(other.server.port, other.server.token);
    try {
      await client.request('document/attach', { documentId: other.documentId });
      await client.request('event/create', { documentId: other.documentId, componentId: 'e2', name: 'MouseEnter' });
    } finally {
      client.close();
    }

    await until('the stub and the attribute', () => /go_MouseEnter\(object sender, System\.Windows\.Input\.MouseEventArgs e\)/.test(code.getText()) && /MouseEnter="go_MouseEnter"/.test(other.document.getText()));
    // The stub went into the unsaved buffer: the typed method is still there, the disk has neither.
    assert.match(code.getText(), /private void Typed\(\) \{ \}/);
    assert.doesNotMatch(readFileSync(code.uri.fsPath, 'utf8'), /Typed|go_MouseEnter/);

    // One undo, from the XAML's editor, reverts both files.
    await vscode.window.showTextDocument(other.document, { preview: false });
    await vscode.commands.executeCommand('undo');
    await until('both files reverted', () => code.getText() === codeBefore && other.document.getText() === xamlBefore, 10_000);
  });

  it('shows the Resources view of a document; its rename reaches the buffer as one VS Code undo step, and a drop writes its reference (Phase 16s)', async () => {
    const uri = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, 'Resources.xaml');
    await vscode.commands.executeCommand('vscode.openWith', uri, 'wpfnt.designer');
    const other = await until('the Resources designer', () => api.designers.all.find(d => d.document.uri.fsPath === uri.fsPath && d.documentId !== undefined && d.sync !== undefined), 90_000);
    await until('the designer to be active', () => api.designers.active === other);
    const original = other.document.getText();
    await vscode.commands.executeCommand('workbench.view.extension.wpfntDesigner');
    await vscode.commands.executeCommand('wpfntDesigner.resources.focus');
    const view = api.panels.get('resources')!;
    await until('the resources view to attach', () => view.attached === other.documentId);

    // The view's page lists the document's resources.
    const port = Number(process.env.WPFNT_TEST_DEBUG_PORT);
    assert.ok(port > 0, 'runTest.ts starts VS Code with a DevTools port');
    const content = `document.getElementById('active-frame')?.contentDocument`;
    const frame = await until('the resources view\'s frame', async () => {
      for (const target of (await DevTools.targets(port)).filter(t => t.url.startsWith('vscode-webview://') && t.webSocketDebuggerUrl)) {
        const candidate = await DevTools.connect(target);
        const ours = await candidate.evaluate<boolean>(`(() => { const d = ${content}; return !!d && d.body.dataset.panel === 'resources' && d.body.dataset.documentId === '${other.documentId}'; })()`).catch(() => false);
        if (ours) return candidate;
        candidate.close();
      }

      return undefined;
    });
    try {
      const keys = (): Promise<string> => frame.evaluate<string>(`[...${content}.querySelectorAll('#res-list .res-row')].map(r => r.dataset.key).join(' ')`);
      await until('the rows', async () => (await keys()) === 'Accent OkStyle');

      // Rename in the view, as a user does: F2 on the row, the new key, Enter.
      await frame.evaluate(`(() => {
        const d = ${content};
        const row = d.querySelector('.res-row[data-key="Accent"]');
        row.focus();
        row.dispatchEvent(new KeyboardEvent('keydown', { key: 'F2', bubbles: true }));
        const box = d.querySelector('.res-rename');
        box.value = 'Brand';
        box.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
      })()`);
      const renamed = original.replace('x:Key="Accent"', 'x:Key="Brand"').replace('{StaticResource Accent}', '{StaticResource Brand}');
      await until('the rename in the buffer', () => other.document.getText() === renamed);
      await until('the view to show the new key', async () => (await keys()) === 'Brand OkStyle');

      // One VS Code undo takes the definition and the reference back.
      await vscode.window.showTextDocument(other.document, { preview: false });
      await vscode.commands.executeCommand('undo');
      assert.equal(other.document.getText(), original);

      // A drop (resource/apply, what the designer page sends for a row dropped on the Button) writes the reference.
      await vscode.commands.executeCommand('vscode.openWith', uri, 'wpfnt.designer');
      const client = await RpcClient.connect(other.server.port, other.server.token);
      try {
        await client.request('document/attach', { documentId: other.documentId });
        await until('the server to see the undo', async () => (await client.request<{ text: string }>('document/text', { documentId: other.documentId })).text === original);
        const outline = await client.request<{ nodes: { componentId: string; name?: string }[] }>('document/outline', { documentId: other.documentId });
        const button = outline.nodes.find(n => n.name === 'ok')!.componentId;
        const applied = await client.request<{ propertyName: string }>('resource/apply', { documentId: other.documentId, componentId: button, key: 'Accent' });
        assert.equal(applied.propertyName, 'Background');
      } finally {
        client.close();
      }

      await until('the drop in the buffer', () => other.document.getText().includes('BorderBrush="{StaticResource Accent}" Background="{StaticResource Accent}"/>'));
    } finally {
      frame.close();
    }
  });

  it('opens the code-behind at a new handler: the page\'s openCode message makes the C# editor active at the method (Phase 16q)', async () => {
    const xaml = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, 'Handlers.xaml');
    await vscode.commands.executeCommand('vscode.openWith', xaml, 'wpfnt.designer');
    const other = await until('the Handlers designer', () => api.designers.all.find(d => d.document.uri.fsPath === xaml.fsPath && d.documentId !== undefined && d.sync !== undefined), 90_000);
    const client = await RpcClient.connect(other.server.port, other.server.token);
    let created: { handler: string; codePath: string; line: number; column: number };
    let viewCode: { path: string; line: number; column: number };
    try {
      await client.request('document/attach', { documentId: other.documentId });
      // What the events tab does: event/create, then the openCode message with the handler's place.
      created = await client.request('event/create', { documentId: other.documentId, componentId: 'e2', name: 'MouseEnter' });
      viewCode = await client.request('code/locate', { documentId: other.documentId });
    } finally {
      client.close();
    }

    assert.equal(created.codePath, xaml.fsPath + '.cs');
    await api.designers.receive(other, other.document, { type: 'openCode', path: created.codePath, line: created.line, column: created.column });
    const editor = await until('the code-behind editor', () => {
      const active = vscode.window.activeTextEditor;
      return active?.document.uri.fsPath === created.codePath ? active : undefined;
    });
    const at = editor.selection.active;
    assert.equal(at.line, created.line - 1);
    assert.equal(at.character, created.column - 1);
    assert.equal(editor.document.lineAt(at.line).text.slice(at.character).split('(')[0], 'go_MouseEnter');

    // View Code (F7): the class.
    await api.designers.receive(other, other.document, { type: 'openCode', path: viewCode.path, line: viewCode.line, column: viewCode.column });
    await until('the class selected', () => vscode.window.activeTextEditor?.selection.active.line === viewCode.line - 1);
    const classLine = vscode.window.activeTextEditor!.document.lineAt(viewCode.line - 1).text;
    assert.equal(classLine.slice(viewCode.column - 1).split(' ')[0], 'Handlers');
  });

  it('takes Tab, F2, Space and Alt+click on the surface in the webview, and a double-click opens the Button\'s new Click handler in the code-behind (Phase 16l)', async () => {
    const port = Number(process.env.WPFNT_TEST_DEBUG_PORT);
    assert.ok(port > 0, 'runTest.ts starts VS Code with a DevTools port');
    const xaml = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, 'Pointer.xaml');
    await vscode.commands.executeCommand('vscode.openWith', xaml, 'wpfnt.designer');
    const pointer = await until('the Pointer designer', () => api.designers.all.find(d => d.document.uri.fsPath === xaml.fsPath && d.documentId !== undefined && d.sync !== undefined), 90_000);
    await until('the designer to be active', () => api.designers.active === pointer);
    const page = await DevTools.connect((await DevTools.targets(port)).find(t => t.type === 'page' && t.webSocketDebuggerUrl)!);
    const content = `document.getElementById('active-frame')?.contentDocument`;
    let frame: DevTools | undefined;
    for (const target of (await DevTools.targets(port)).filter(t => t.url.startsWith('vscode-webview://') && t.webSocketDebuggerUrl)) {
      const candidate = await DevTools.connect(target);
      const ours = await candidate.evaluate<boolean>(`(() => { const d = ${content}; return !!d && !!d.getElementById('overlay') && d.body.dataset.documentId === '${pointer.documentId}' && !d.body.dataset.panel; })()`).catch(() => false);
      if (ours) {
        frame = candidate;
        break;
      }

      candidate.close();
    }

    assert.ok(frame, 'the Pointer designer\'s webview is a DevTools target');
    try {
      const surface = (name: string): Promise<string | undefined> => frame!.evaluate<string | undefined>(`${content}.getElementById('surface').dataset.${name}`);
      await until('the first frame', async () => Number(await surface('frames')) > 0);
      // A design point in the webview frame's coordinates: the inner page's offset, the overlay's, then zoom and scroll.
      const at = (x: number, y: number): Promise<{ x: number; y: number }> => frame!.evaluate(`(() => {
        const inner = document.getElementById('active-frame').getBoundingClientRect();
        const d = ${content};
        const overlay = d.getElementById('overlay').getBoundingClientRect();
        const s = d.getElementById('surface');
        const zoom = Number(s.dataset.zoom || '1');
        const [sx, sy] = (s.dataset.scroll || '0,0').split(',').map(Number);
        return { x: inner.left + overlay.left + (${x} - sx) * zoom, y: inner.top + overlay.top + (${y} - sy) * zoom };
      })()`);

      // A click on the Button: it is selected and the surface has the focus.
      let p = await at(60, 32);
      await frame.click(p.x, p.y);
      await until('the Button selected', async () => (await surface('selection')) === 'e2');

      // Tab, pressed as a user does (VS Code sees it first): the next element; Shift+Tab back.
      await page.key('Tab', 'Tab', 9);
      await until('Tab to select the next Button', async () => (await surface('selection')) === 'e3');
      await page.key('Tab', 'Tab', 9, { modifiers: 8 });
      await until('Shift+Tab to go back', async () => (await surface('selection')) === 'e2');

      // F2 opens the text box over the Button's text; Escape closes it, writing nothing.
      await page.key('F2', 'F2', 113);
      const boxValue = (): Promise<string | null> => frame!.evaluate<string | null>(`${content}.getElementById('text-edit')?.value ?? null`);
      assert.equal(await until('the text box', async () => (await boxValue()) ?? undefined), 'Press');
      await page.key('Escape', 'Escape', 27);
      await until('the text box to close', async () => (await boxValue()) === null);

      // Space held arms panning (the hand cursor); let go, it is off again.
      await page.key(' ', 'Space', 32, { type: 'down', text: ' ' });
      await until('Space to reach the surface', async () => (await surface('space')) === 'true');
      await page.key(' ', 'Space', 32, { type: 'up' });
      await until('Space released', async () => (await surface('space')) === undefined);
      assert.doesNotMatch(pointer.document.getText(), /Click=/);

      // Alt+click, Alt held as a user holds it (VS Code sees the key first): the Canvas behind the Button. VS Code's
      // menu bar does not take the focus: Tab still reaches the surface afterwards.
      p = await at(60, 32);
      await page.key('Alt', 'AltLeft', 18, { type: 'down', modifiers: 1 });
      await frame.click(p.x, p.y, 1, 1);
      await page.key('Alt', 'AltLeft', 18, { type: 'up' });
      await until('Alt+click to select the Canvas behind the Button', async () => (await surface('selection')) === 'e1');
      await page.key('Tab', 'Tab', 9);
      await until('Tab after Alt+click', async () => (await surface('selection')) === 'e2');

      // A double-click on the Button: Click="press_Click" in the buffer, and the C# editor opens at the new method.
      p = await at(60, 32);
      await frame.click(p.x, p.y, 2);
      await until('the attribute in the buffer', () => /Click="press_Click"/.test(pointer.document.getText()));
      // The editor opens, then its caret goes to the method (two steps: wait for both).
      const editor = await until('the code-behind editor at the handler', () => {
        const active = vscode.window.activeTextEditor;
        if (active?.document.uri.fsPath !== xaml.fsPath + '.cs') return undefined;
        const at = active.selection.active;
        return active.document.lineAt(at.line).text.slice(at.character).split('(')[0] === 'press_Click' ? active : undefined;
      });
      assert.match(editor.document.getText(), /private void press_Click\(object sender, System\.Windows\.RoutedEventArgs e\)/);
    } finally {
      frame.close();
      page.close();
    }
  });

  it('offers the designer\'s MCP launcher and the WPF NT docs\' MCP server to Copilot when wpfNT.designer.mcp is on', async () => {
    // A stdio definition, the launcher next to the server with no port or token, and the docs' server over HTTP.
    const definitions = api.mcpDefinitions();
    assert.equal(definitions.length, 2);
    const definition = definitions[0] as vscode.McpStdioServerDefinition;
    assert.match(definition.args[0]!, /wpf-nt-designer-mcp\.dll$/);
    const docs = definitions[1] as vscode.McpHttpServerDefinition;
    assert.equal(docs.label, 'WPF NT Docs');
    assert.equal(docs.uri.toString(), 'https://wpf-nt.org/mcp');
    assert.equal(JSON.stringify(definition).includes(designer.server.token), false);

    // The server's endpoint the launcher forwards to answers with the token, and only with it.
    const url = `http://127.0.0.1:${designer.server.port}/mcp`;
    const initialize = JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'test', version: '1' } } });
    const headers = { 'Content-Type': 'application/json', Accept: 'application/json, text/event-stream' };
    const ok = await fetch(url, { method: 'POST', headers: { ...headers, Authorization: `Bearer ${designer.server.token}` }, body: initialize });
    assert.equal(ok.status, 200);
    assert.match(await ok.text(), /"name":"wpf-nt-designer"/);
    const refused = await fetch(url, { method: 'POST', headers, body: initialize });
    assert.equal(refused.status, 401);
  });

  it('mirrors the snapping settings and the server\'s options both ways (Phase 16b)', async () => {
    const config = () => vscode.workspace.getConfiguration('wpfNT.designer');
    const options = async () => {
      const { version: _, ...rest } = await probe.request<{ snapToGrid: boolean; snapToSnapLines: boolean; showGrid: boolean; gridSize: number; version: number }>('designer/options', {});
      return rest;
    };
    assert.deepEqual(await options(), { snapToGrid: false, snapToSnapLines: true, showGrid: false, gridSize: 8 });
    assert.deepEqual(snapArguments(snapSettings()), []); // a server starts with no switches for the defaults
    try {
      // Two settings changed in quick succession, not waiting for each other, reach the running server, and the
      // server's notifications of the first one do not undo the second in the settings.
      await Promise.all([
        config().update('snapToGrid', true, vscode.ConfigurationTarget.Global),
        config().update('gridSize', 16, vscode.ConfigurationTarget.Global),
      ]);
      await until('the server to take the settings', async () => {
        await api.snapping.idle();
        const now = await options();
        return now.snapToGrid && now.gridSize === 16;
      });
      await api.snapping.idle();
      assert.equal(config().get<number>('gridSize'), 16);
      assert.equal(config().get<boolean>('snapToGrid'), true);
      assert.deepEqual(snapArguments(snapSettings()), ['--snap-to-grid', '--grid-size', '16']); // and the next server starts with them

      // A toolbar button of the designer page sends designer/options over its own connection, as the probe does here:
      // the settings follow the server.
      // The write-back's two change events (one per key) each queue a reconcile: wait for both events, then for the
      // mirror, so the check below runs after anything they could have sent.
      let events = 0;
      const listener = vscode.workspace.onDidChangeConfiguration(e => {
        if (e.affectsConfiguration('wpfNT.designer.showGrid') || e.affectsConfiguration('wpfNT.designer.snapToSnapLines')) events++;
      });
      let pressed: { version: number };
      try {
        pressed = await probe.request<{ version: number }>('designer/options', { showGrid: true, snapToSnapLines: false });
        await until('the settings to follow the server', () => config().get<boolean>('showGrid') === true && config().get<boolean>('snapToSnapLines') === false && events >= 2);
        await api.snapping.idle();
      } finally {
        listener.dispose();
      }

      assert.equal(config().get<boolean>('snapToGrid'), true);
      assert.equal(config().get<number>('gridSize'), 16);
      // Writing them back did not bounce: the server still has what the button set, at the button's version.
      assert.deepEqual(await options(), { snapToGrid: true, snapToSnapLines: false, showGrid: true, gridSize: 16 });
      assert.equal((await probe.request<{ version: number }>('designer/options', {})).version, pressed.version);

      // A grid size the server would refuse is not sent: the default goes instead.
      await config().update('gridSize', 1000, vscode.ConfigurationTarget.Global);
      await until('the server to take the default size', async () => (await options()).gridSize === 8);
      assert.equal(snapSettings().gridSize, 8);
    } finally {
      for (const key of ['snapToGrid', 'snapToSnapLines', 'showGrid', 'gridSize']) await config().update(key, undefined, vscode.ConfigurationTarget.Global);
    }

    await until('the server to go back to the defaults', async () => {
      const now = await options();
      return !now.snapToGrid && now.snapToSnapLines && !now.showGrid && now.gridSize === 8;
    });
  });

  // Last: it starts a second server (the App project's), which the tests above do not expect.
  it('defines a resource in App.xaml\'s open, unsaved buffer with the reference, and one VS Code undo reverts both (Phase 16g)', async () => {
    const folder = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, 'App');
    const appUri = vscode.Uri.joinPath(folder, 'App.xaml');
    const view = vscode.Uri.joinPath(folder, 'Orders.xaml');
    const app = await vscode.workspace.openTextDocument(appUri);
    await vscode.window.showTextDocument(app, { preview: false });
    const typed = new vscode.WorkspaceEdit();
    const accent = app.getText().indexOf('        <SolidColorBrush x:Key="Accent"');
    typed.insert(app.uri, app.positionAt(accent), '        <SolidColorBrush x:Key="Typed" Color="Red"/>\n');
    assert.ok(await vscode.workspace.applyEdit(typed));
    const appBefore = app.getText();
    const disk = readFileSync(appUri.fsPath, 'utf8');
    assert.equal(app.isDirty, true);

    await vscode.commands.executeCommand('vscode.openWith', view, 'wpfnt.designer');
    const orders = await until('the Orders designer', () => api.designers.all.find(d => d.document.uri.fsPath === view.fsPath && d.documentId !== undefined && d.sync !== undefined) ?? (api.designers.all.find(d => d.document.uri.fsPath === view.fsPath)?.error ? Promise.reject(new Error(api.designers.all.find(d => d.document.uri.fsPath === view.fsPath)!.error)) : undefined), 90_000);
    const viewBefore = orders.document.getText();
    const client = await RpcClient.connect(orders.server.port, orders.server.token);
    let key: string | undefined;
    try {
      await client.request('document/attach', { documentId: orders.documentId });
      const targets = await client.request<{ targets: { kind: string; path?: string }[] }>('resource/targets', { documentId: orders.documentId });
      assert.deepEqual(targets.targets.map(t => t.kind), ['document', 'application']);
      ({ key } = await client.request<{ key?: string }>('resource/create', { documentId: orders.documentId, componentId: 'e2', kind: 'styleEmpty', targetPath: appUri.fsPath }));
    } finally {
      client.close();
    }

    assert.equal(key, 'ButtonStyle1');
    await until('the resource and the reference', () => app.getText().includes('<Style x:Key="ButtonStyle1" TargetType="{x:Type Button}"/>') && orders.document.getText().includes('Style="{DynamicResource ButtonStyle1}"'));
    // Into the unsaved buffer, after the typed resource; nothing on disk.
    assert.match(app.getText(), /<SolidColorBrush x:Key="Typed" Color="Red"\/>/);
    assert.equal(readFileSync(appUri.fsPath, 'utf8'), disk);
    assert.equal(orders.document.isDirty, true);

    // One undo, from the XAML's editor, reverts both files.
    await vscode.window.showTextDocument(orders.document, { preview: false });
    await vscode.commands.executeCommand('undo');
    await until('both files reverted', () => app.getText() === appBefore && orders.document.getText() === viewBefore, 10_000);
  });

  it('types in the XAML and defines in App.xaml at once: no stall, and both files agree (Phase 16g)', async () => {
    const folder = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, 'App');
    const appUri = vscode.Uri.joinPath(folder, 'App.xaml');
    const view = vscode.Uri.joinPath(folder, 'Orders.xaml');
    const app = await vscode.workspace.openTextDocument(appUri);
    const orders = await until('the Orders designer', () => api.designers.all.find(d => d.document.uri.fsPath === view.fsPath && d.documentId !== undefined && d.sync !== undefined), 90_000);
    const count = (text: string, pattern: RegExp) => (text.match(pattern) ?? []).length;
    const client = await RpcClient.connect(orders.server.port, orders.server.token);
    try {
      await client.request('document/attach', { documentId: orders.documentId });
      // The previous test's undo reaches the server 150 ms after the buffer: start from a designer that has the buffer.
      await until('the designer and the buffer to agree', async () => (await client.request<{ text: string }>('document/text', { documentId: orders.documentId })).text === orders.document.getText(), 10_000);
      // At once, and once the buffer's own document/update is on its way (150 ms after typing).
      for (const [n, delay] of [[1, 0], [2, 170]] as const) {
        const refs = count(orders.document.getText(), /\{DynamicResource ButtonStyle\d+\}/g);
        const styles = count(app.getText(), /<Style x:Key="ButtonStyle\d+"/g);
        const text = orders.document.getText();
        const typed = new vscode.WorkspaceEdit();
        const height = /Height="2\d"/.exec(text)!;
        typed.replace(orders.document.uri, new vscode.Range(orders.document.positionAt(height.index), orders.document.positionAt(height.index + height[0].length)), `Height="${24 + n}"`);
        assert.ok(await vscode.workspace.applyEdit(typed));
        if (delay) await new Promise(r => setTimeout(r, delay));
        const started = Date.now();
        const outcome = await client.request('resource/create', { documentId: orders.documentId, componentId: 'e2', kind: 'styleEmpty', targetPath: appUri.fsPath }).then(r => JSON.stringify(r), e => (e as Error).message);
        // A stall waits out the server's 15 s host request timeout; a slow runner (Intel macOS) takes about 9 s without one.
        assert.ok(Date.now() - started < 12_000, `resource/create took ${Date.now() - started} ms`);
        // The designer ends up with the buffer, the typing kept, and the reference and the resource both made or both not.
        let server = '';
        await until('the designer to have the buffer', async () => (server = (await client.request<{ text: string }>('document/text', { documentId: orders.documentId })).text) === orders.document.getText(), 10_000)
          .catch(e => { throw new Error(`${(e as Error).message} (round ${n}, outcome ${String(outcome)})\nserver:\n${server}\nbuffer:\n${orders.document.getText()}`); });
        assert.match(orders.document.getText(), new RegExp(`Height="${24 + n}"`));
        // Both made or both not. (Counted by the new key: once the button has a Style, a second one replaces it, and with
        // Phase 16h's rebase the first round's step is no longer dropped, so the button has one by round 2.)
        const key = /"key":"(\w+)"/.exec(outcome)?.[1];
        assert.equal(count(app.getText(), /<Style x:Key="ButtonStyle\d+"/g) - styles, key ? 1 : 0, `round ${n}, outcome ${outcome}`);
        assert.equal(key ? orders.document.getText().includes(`{DynamicResource ${key}}`) : count(orders.document.getText(), /\{DynamicResource ButtonStyle\d+\}/g) === refs, true, `round ${n}, outcome ${outcome}`);
      }
    } finally {
      client.close();
    }
  });

  it('does not apply designer edits on a base the buffer does not have, and sends the buffer instead (Phase 16g)', async () => {
    const text = designer.document.getText();
    const sent = new Promise(resolve => designer.sync!.onDidSync.event(kind => kind === 'sent' && resolve(kind)));
    // A document/sourceChanged whose base is not the text this buffer agreed on with the server.
    (designer.rpc as unknown as { receive(text: string): void }).receive(JSON.stringify({
      jsonrpc: '2.0', method: 'document/sourceChanged',
      params: { documentId: designer.documentId, path: designer.document.uri.fsPath, edits: [{ start: 0, length: 0, newText: 'X' }], baseHash: '0'.repeat(64) },
    }));
    await sent;
    assert.equal(designer.document.getText(), text);
    assert.equal((await probe.request<{ text: string }>('document/text', { documentId: designer.documentId })).text, text);
  });

  it('refuses to read or edit a file outside the workspace for the server (Phase 16g)', async () => {
    const handlers = (designer.rpc as unknown as { requestHandlers: Map<string, (p: unknown) => Promise<unknown>> }).requestHandlers;
    const outside = join(tmpdir(), 'outside-the-workspace.xaml');
    await assert.rejects(handlers.get('host/readFile')!({ path: outside }), /not in the workspace/);
    await assert.rejects(handlers.get('host/editFile')!({ path: outside, edits: [{ start: 0, length: 0, newText: 'x' }], baseHash: '', documentId: designer.documentId }), /not in the workspace/);
  });

  it('a buffer update that left before a designer step reached the buffer does not take the step back (Phase 16g)', async () => {
    const folder = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, 'App');
    const appUri = vscode.Uri.joinPath(folder, 'App.xaml');
    const view = vscode.Uri.joinPath(folder, 'Orders.xaml');
    const app = await vscode.workspace.openTextDocument(appUri);
    const orders = await until('the Orders designer', () => api.designers.all.find(d => d.document.uri.fsPath === view.fsPath && d.documentId !== undefined && d.sync !== undefined), 90_000);
    const sync = orders.sync!;
    const client = await RpcClient.connect(orders.server.port, orders.server.token);
    try {
      await client.request('document/attach', { documentId: orders.documentId });
      const serverText = async () => (await client.request<{ text: string }>('document/text', { documentId: orders.documentId })).text;
      await until('the designer and the buffer to agree', async () => (await serverText()) === orders.document.getText(), 10_000);
      const count = (text: string, pattern: RegExp) => (text.match(pattern) ?? []).length;
      const refs = count(orders.document.getText(), /\{DynamicResource ButtonStyle\d+\}/g);
      const styles = count(app.getText(), /<Style x:Key="ButtonStyle\d+"/g);

      // A forced update of the agreed text (as the IDE sends after a refusal) has read the buffer; before it reaches the
      // server, a Define in App.xaml goes through (host/editFile is accepted: the buffer is the agreed text).
      let key: string | undefined;
      sync.beforeUpdate = async () => {
        sync.beforeUpdate = undefined;
        ({ key } = await client.request<{ key?: string }>('resource/create', { documentId: orders.documentId, componentId: 'e2', kind: 'styleEmpty', targetPath: appUri.fsPath }));
      };
      await (sync as unknown as { send(force: boolean): Promise<void> }).send(true);

      // The step is in both buffers, and the late update did not take it back on the server: the designer still has
      // what the buffer has.
      assert.ok(key);
      assert.ok(orders.document.getText().includes(`Style="{DynamicResource ${key}}"`));
      assert.equal(count(orders.document.getText(), /\{DynamicResource ButtonStyle\d+\}/g), Math.max(refs, 1));
      assert.equal(count(app.getText(), /<Style x:Key="ButtonStyle\d+"/g), styles + 1);
      await until('the designer to keep the step', async () => (await serverText()) === orders.document.getText(), 10_000);
    } finally {
      sync.beforeUpdate = undefined;
      client.close();
    }
  });

  it('keeps typing in the XAML that lands while a designer edit of another file is applied (Phase 16g)', async () => {
    const appUri = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, 'App', 'App.xaml');
    const app = await vscode.workspace.openTextDocument(appUri);
    const handlers = (designer.rpc as unknown as { requestHandlers: Map<string, (p: unknown) => Promise<unknown>> }).requestHandlers;
    const before = app.getText();
    // An edit of another file only (a code-behind stub whose wiring is there already), then typing in the XAML at once.
    const pending = handlers.get('host/editFile')!({ path: appUri.fsPath, edits: [{ start: 0, length: 0, newText: '<!-- edited -->\n' }], baseHash: textHash(before), documentId: designer.documentId });
    const text = designer.document.getText();
    const at = text.indexOf('Width="');
    const typed = new vscode.WorkspaceEdit();
    typed.insert(designer.document.uri, designer.document.positionAt(at), 'MinWidth="10" ');
    assert.ok(await vscode.workspace.applyEdit(typed));
    assert.deepEqual(await pending, { applied: true });
    assert.ok(app.getText().startsWith('<!-- edited -->'));
    await until('the server to see the typing', async () => (await probe.request<{ text: string }>('document/text', { documentId: designer.documentId })).text === designer.document.getText(), 10_000);
    assert.match(designer.document.getText(), /MinWidth="10"/);
  });

  it('rebases a designer edit that crossed typing in the buffer: both end up in the text (Phase 16h)', async () => {
    const sync = designer.sync!;
    await until('the designer and the buffer to agree', async () => (await probe.request<{ text: string }>('document/text', { documentId: designer.documentId })).text === designer.document.getText(), 10_000);
    // The buffer's document/update has read the typed text; before it reaches the server, a property/set goes through
    // there (its document/sourceChanged, against the text before the typing, waits behind the update here).
    let set: Promise<unknown> | undefined;
    sync.beforeUpdate = async () => {
      sync.beforeUpdate = undefined;
      set = probe.request('property/set', { documentId: designer.documentId, componentIds: ['e2'], name: 'Content', text: 'Rebased' });
      await set;
    };
    try {
      const text = designer.document.getText();
      const typed = new vscode.WorkspaceEdit();
      typed.insert(designer.document.uri, designer.document.positionAt(text.indexOf('<Canvas') + '<Canvas'.length), ' Tag="typed"');
      assert.ok(await vscode.workspace.applyEdit(typed));
      await until('the property edit to be sent', () => set);
      await set;
      // The typing (earlier in the file) and the designer's edit are both in the buffer, and the server agrees.
      await until('both in the buffer', () => /<Canvas Tag="typed"/.test(designer.document.getText()) && /Content="Rebased"/.test(designer.document.getText()), 10_000);
      await until('the server to have the buffer', async () => (await probe.request<{ text: string }>('document/text', { documentId: designer.documentId })).text === designer.document.getText(), 10_000);
      assert.equal(await serverValue('e2', 'Content'), 'Rebased');
    } finally {
      sync.beforeUpdate = undefined;
    }
  });

  it('renames an App.xaml key from the Resources panel in App.xaml\'s open, unsaved buffer with the reference, and one VS Code undo reverts both (Phase 16s)', async () => {
    const folder = vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, 'App');
    const appUri = vscode.Uri.joinPath(folder, 'App.xaml');
    const view = vscode.Uri.joinPath(folder, 'Orders.xaml');
    const app = await vscode.workspace.openTextDocument(appUri);
    await vscode.window.showTextDocument(app, { preview: false });
    // An unsaved change in App.xaml: the rename must go into this buffer, not the disk.
    const typed = new vscode.WorkspaceEdit();
    typed.insert(app.uri, app.positionAt(app.getText().indexOf('    <Application.Resources>')), '    <!-- unsaved -->\n');
    assert.ok(await vscode.workspace.applyEdit(typed));
    assert.equal(app.isDirty, true);
    const disk = readFileSync(appUri.fsPath, 'utf8');

    await vscode.commands.executeCommand('vscode.openWith', view, 'wpfnt.designer');
    const orders = await until('the Orders designer', () => api.designers.all.find(d => d.document.uri.fsPath === view.fsPath && d.documentId !== undefined && d.sync !== undefined), 90_000);
    const client = await RpcClient.connect(orders.server.port, orders.server.token);
    try {
      await client.request('document/attach', { documentId: orders.documentId });
      // A reference to App.xaml's Accent in the document first, typed in its buffer.
      const reference = new vscode.WorkspaceEdit();
      reference.insert(orders.document.uri, orders.document.positionAt(orders.document.getText().indexOf('Content="OK"')), 'Background="{StaticResource Accent}" ');
      assert.ok(await vscode.workspace.applyEdit(reference));
      await until('the server to see the reference', async () => (await client.request<{ text: string }>('document/text', { documentId: orders.documentId })).text === orders.document.getText(), 10_000);
      const appBefore = app.getText();
      const viewBefore = orders.document.getText();

      const renamed = await client.request<{ references: number; files: string[] }>('resource/rename', { documentId: orders.documentId, scope: appUri.fsPath, oldKey: 'Accent', newKey: 'Brand' });
      assert.equal(renamed.references, 1);
      // The server names the file by its real path (on Windows not the 8.3 short name a temporary folder can have).
      assert.deepEqual(renamed.files.map(f => realpathSync.native(f)), [realpathSync.native(appUri.fsPath)]);
      await until('the rename in both buffers', () => app.getText() === appBefore.replace('x:Key="Accent"', 'x:Key="Brand"') && orders.document.getText() === viewBefore.replace('{StaticResource Accent}', '{StaticResource Brand}'));
      assert.equal(readFileSync(appUri.fsPath, 'utf8'), disk);

      // One undo, from the XAML's editor, reverts both files.
      await vscode.window.showTextDocument(orders.document, { preview: false });
      await vscode.commands.executeCommand('undo');
      await until('both files reverted', () => app.getText() === appBefore && orders.document.getText() === viewBefore, 10_000);
    } finally {
      client.close();
    }
  });

  // The suite's designer of View.xaml made the active editor where it is (opening the file again in another group would
  // open a second designer there).
  async function showDesigner(): Promise<void> {
    designer.panel.reveal(designer.panel.viewColumn);
    await until('the designer to be active', () => api.designers.active === designer);
  }

  it('reverts the file from VS Code: the buffer, the server, the split view\'s pane and the outline all take the file\'s text again', async () => {
    // Each variant starts from the saved file, changes the text one way, and runs VS Code's File: Revert File on the
    // designer: the buffer, the server's text, the XAML pane and the outline must all be the file's again.
    await showDesigner();
    const serverText = async (): Promise<string> => (await probe.request<{ text: string }>('document/text', { documentId: designer.documentId })).text;
    await until('the designer and the buffer to agree', async () => (await serverText()) === designer.document.getText(), 10_000);
    if (designer.document.isDirty) assert.ok(await designer.document.save());
    const disk = readFileSync(file.fsPath, 'utf8');
    assert.equal(designer.document.getText(), disk);
    const names = async (): Promise<string> => (await probe.request<{ nodes: { typeName: string; name?: string }[] }>('document/outline', { documentId: designer.documentId })).nodes.map(n => `${n.typeName}:${n.name ?? ''}`).join(' ');
    const diskNames = await names();
    const { page, frame } = await designerFrame();
    try {
      const pane = (): Promise<string> => frame.evaluate<string>(`${CONTENT}.getElementById('xaml-text').value`);
      const caretAfter = (marker: string): Promise<void> => frame.evaluate(`(() => { const d = ${CONTENT}; const t = d.getElementById('xaml-text'); t.focus(); const at = t.value.indexOf(${JSON.stringify(marker)}) + ${marker.length}; t.setSelectionRange(at, at); })()`);
      await frame.evaluate(`(() => { const d = ${CONTENT}; if (d.getElementById('xaml-pane').hidden) d.getElementById('tb-split').click(); })()`);
      await until('the pane to show the file', async () => (await pane()) === disk, 10_000).catch(async e => { throw new Error(`${e.message} Pane: ${JSON.stringify(await pane())} Disk: ${JSON.stringify(disk)} Server: ${JSON.stringify(await serverText())}`); });

      const bufferEdit = async (from: string, to: string): Promise<void> => {
        const text = designer.document.getText();
        const at = text.indexOf(from);
        assert.ok(at >= 0, from);
        const edit = new vscode.WorkspaceEdit();
        edit.replace(designer.document.uri, new vscode.Range(designer.document.positionAt(at), designer.document.positionAt(at + from.length)), to);
        assert.ok(await vscode.workspace.applyEdit(edit));
      };
      const revert = async (variant: string): Promise<void> => {
        await showDesigner();
        // The tab's dirty mark can follow a pane edit that reached the buffer a moment later on a loaded machine.
        await until(`${variant}: dirty before the revert`, () => designer.document.isDirty, 5_000);
        await vscode.commands.executeCommand('workbench.action.files.revert');
        await until(`${variant}: the buffer to be the file`, () => designer.document.getText() === disk && !designer.document.isDirty, 10_000);
        await until(`${variant}: the server to have the file`, async () => (await serverText()) === disk, 10_000).catch(async e => { throw new Error(`${e.message} Server: ${JSON.stringify(await serverText())}`); });
        await until(`${variant}: the pane to show the file`, async () => (await pane()) === disk, 10_000).catch(async e => { throw new Error(`${e.message} Pane: ${JSON.stringify(await pane())}`); });
        await until(`${variant}: the outline to be the file's`, async () => (await names()) === diskNames, 10_000);
        // And it stays so (nothing late puts the old text back).
        await new Promise(r => setTimeout(r, 1000));
        assert.equal(designer.document.getText(), disk, variant);
        assert.equal(await serverText(), disk, variant);
        assert.equal(await pane(), disk, variant);
      };

      // 1. A valid edit in the buffer.
      await bufferEdit('x:Name="ok"', 'x:Name="okBuffer"');
      await until('the pane to show the buffer edit', async () => (await pane()).includes('x:Name="okBuffer"'), 10_000);
      await revert('a valid buffer edit');

      // 2. An edit in the buffer that makes the XAML unparsable.
      await bufferEdit('</Canvas>', '</Canvas');
      await new Promise(r => setTimeout(r, 1500));
      await revert('an unparsable buffer edit');

      // 3. A valid edit, then an unparsable one, in the buffer.
      await bufferEdit('x:Name="ok"', 'x:Name="okFirst"');
      await until('the pane to show the first edit', async () => (await pane()).includes('x:Name="okFirst"'), 10_000);
      await bufferEdit('<Button ', '<Button <');
      await new Promise(r => setTimeout(r, 1500));
      await revert('a valid then an unparsable buffer edit');

      // 4. A valid edit typed in the pane.
      await caretAfter('x:Name="ok');
      await page.send('Input.insertText', { text: 'Pane' });
      await until('the pane edit in the buffer', () => designer.document.getText().includes('x:Name="okPane"'), 10_000);
      await revert('a valid pane edit');

      // 5. A valid edit, then one that makes the XAML unparsable, typed in the pane.
      await caretAfter('x:Name="ok');
      await page.send('Input.insertText', { text: 'Typed' });
      await until('the pane edit in the buffer', () => designer.document.getText().includes('x:Name="okTyped"'), 10_000);
      await new Promise(r => setTimeout(r, 1200));
      await caretAfter('<Button');
      await page.send('Input.insertText', { text: ' <' });
      await new Promise(r => setTimeout(r, 1500));
      await revert('a valid then an unparsable pane edit');

      // 6. Unparsable XAML typed in the pane is the document's text: it reaches the buffer and the server, and a
      // revert takes the file's text back everywhere. The tab is first dirty with the file's own text (an edit and one
      // that puts the text back), as after a round trip.
      await bufferEdit('x:Name="ok"', 'x:Name="okBack"');
      await until('the pane to show the buffer edit', async () => (await pane()).includes('x:Name="okBack"'), 10_000);
      await bufferEdit('x:Name="okBack"', 'x:Name="ok"');
      await until('the pane to show the edit put back', async () => (await pane()) === disk, 10_000);
      assert.equal(designer.document.isDirty, true);
      await caretAfter('<Button');
      await page.send('Input.insertText', { text: ' <' });
      await new Promise(r => setTimeout(r, 1500));
      assert.match(await pane(), /<Button < x:Name="ok"/);
      await until('the unparsable pane text in the buffer', () => designer.document.getText() === disk.replace('<Button x:Name="ok"', '<Button < x:Name="ok"'), 10_000);
      await until('the server to have the unparsable text', async () => (await serverText()) === designer.document.getText(), 10_000);
      await revert('unparsable pane text');
    } finally {
      frame.close();
      page.close();
    }
  });

  it('saves unparsable text typed in the split view\'s pane through VS Code, with or without formatting, and the pane keeps it', async () => {
    await showDesigner();
    const serverText = async (): Promise<string> => (await probe.request<{ text: string }>('document/text', { documentId: designer.documentId })).text;
    const { page, frame } = await designerFrame();
    try {
      const pane = (): Promise<string> => frame.evaluate<string>(`${CONTENT}.getElementById('xaml-text').value`);
      await frame.evaluate(`(() => { const d = ${CONTENT}; if (d.getElementById('xaml-pane').hidden) d.getElementById('tb-split').click(); })()`);
      // A buffer edit that parses (the tab is dirty), then unparsable typing in the pane, which is the document's text
      // and reaches the buffer; then a save (File: Save, then File: Save without Formatting) writes it to the
      // file, the buffer is clean and the pane keeps what was typed.
      for (const [name, command] of [['okSaved', 'workbench.action.files.save'], ['okSavedAgain', 'workbench.action.files.saveWithoutFormatting']]) {
        const text = designer.document.getText();
        const at = text.search(/<Button (< )*x:Name="ok[A-Za-z]*"/);
        const old = /<Button (< )*x:Name="ok[A-Za-z]*"/.exec(text)![0];
        const edit = new vscode.WorkspaceEdit();
        edit.replace(designer.document.uri, new vscode.Range(designer.document.positionAt(at), designer.document.positionAt(at + old.length)), `<Button x:Name="${name}"`);
        assert.ok(await vscode.workspace.applyEdit(edit));
        await until('the pane to show the buffer edit', async () => (await pane()) === designer.document.getText(), 10_000);
        await until('the server to have the buffer', async () => (await serverText()) === designer.document.getText(), 10_000);
        await frame.evaluate(`(() => { const d = ${CONTENT}; const t = d.getElementById('xaml-text'); t.focus(); const at = t.value.indexOf('<Button') + 7; t.setSelectionRange(at, at); })()`);
        await page.send('Input.insertText', { text: ' <' });
        await new Promise(r => setTimeout(r, 1500));
        const typed = await pane();
        assert.match(typed, new RegExp(`<Button < x:Name="${name}"`));
        await until('the typing in the buffer', () => designer.document.getText() === typed, 10_000);
        assert.equal(designer.document.isDirty, true);

        await showDesigner();
        await vscode.commands.executeCommand(command);
        await until(`${command}: the buffer to be saved`, () => !designer.document.isDirty, 10_000);
        assert.match(readFileSync(file.fsPath, 'utf8'), new RegExp(`<Button < x:Name="${name}"`));
        await new Promise(r => setTimeout(r, 1500));
        assert.equal(await pane(), typed, command);
      }

      // While the text does not parse, a designer edit is refused.
      await assert.rejects(probe.request('property/set', { documentId: designer.documentId, componentIds: ['e2'], name: 'Content', text: 'AfterSave' }), /XAML has errors/);
      // Typing that parses again ends it, so the tests after this one start from parsable text.
      const text = designer.document.getText();
      const at = text.indexOf('<Button < ');
      const edit = new vscode.WorkspaceEdit();
      edit.replace(designer.document.uri, new vscode.Range(designer.document.positionAt(at), designer.document.positionAt(at + '<Button < '.length)), '<Button ');
      assert.ok(await vscode.workspace.applyEdit(edit));
      await until('the pane to be the buffer again', async () => (await pane()) === designer.document.getText(), 10_000);
      await probe.request('property/set', { documentId: designer.documentId, componentIds: ['e2'], name: 'Content', text: 'AfterSave' });
      await until('the designer edit in the buffer', () => designer.document.getText().includes('Content="AfterSave"'), 10_000);
    } finally {
      frame.close();
      page.close();
    }
  });

  it('keeps a designer edit that reaches the server while a revert\'s refresh of the unchanged buffer is on its way', async () => {
    await showDesigner();
    const sync = designer.sync!;
    const serverText = async (): Promise<string> => (await probe.request<{ text: string }>('document/text', { documentId: designer.documentId })).text;
    await until('the designer and the buffer to agree', async () => (await serverText()) === designer.document.getText(), 10_000);
    if (designer.document.isDirty) assert.ok(await designer.document.save());
    const { page, frame } = await designerFrame();
    try {
      const pane = (): Promise<string> => frame.evaluate<string>(`${CONTENT}.getElementById('xaml-text').value`);
      await frame.evaluate(`(() => { const d = ${CONTENT}; if (d.getElementById('xaml-pane').hidden) d.getElementById('tb-split').click(); })()`);
      // The tab dirty with the file's own text (an edit and one that puts it back).
      const replace = async (from: string, to: string): Promise<void> => {
        const at = designer.document.getText().indexOf(from);
        assert.ok(at >= 0, from);
        const edit = new vscode.WorkspaceEdit();
        edit.replace(designer.document.uri, new vscode.Range(designer.document.positionAt(at), designer.document.positionAt(at + from.length)), to);
        assert.ok(await vscode.workspace.applyEdit(edit));
      };
      const disk = designer.document.getText();
      const name = /x:Name="ok[A-Za-z]*"/.exec(disk)![0];
      await replace(name, 'x:Name="okRace"');
      await until('the server to have the edit', async () => (await serverText()) === designer.document.getText(), 10_000);
      await replace('x:Name="okRace"', name);
      await until('the server to have the text put back', async () => (await serverText()) === disk, 10_000);
      assert.equal(designer.document.isDirty, true);
      await new Promise(r => setTimeout(r, 300));

      // The revert's refresh (the unchanged buffer, sent against itself) has read the text; before it reaches the server,
      // a designer edit goes through there. The refresh is refused as stale and must not overwrite the edit.
      let set: Promise<unknown> | undefined;
      sync.beforeUpdate = async () => {
        sync.beforeUpdate = undefined;
        set = probe.request('property/set', { documentId: designer.documentId, componentIds: ['e2'], name: 'Content', text: 'Concurrent' });
        await set;
      };
      await vscode.commands.executeCommand('workbench.action.files.revert');
      await until('the refresh to be sent', () => set, 10_000);
      await set;
      await until('the designer edit in the buffer', () => designer.document.getText().includes('Content="Concurrent"'), 10_000);
      await until('the server to have the buffer', async () => (await serverText()) === designer.document.getText(), 10_000);
      await until('the pane to show the buffer', async () => (await pane()) === designer.document.getText(), 10_000);
      // And it stays so.
      await new Promise(r => setTimeout(r, 1500));
      assert.match(designer.document.getText(), /Content="Concurrent"/);
      assert.equal(await serverText(), designer.document.getText());
      assert.equal(await pane(), designer.document.getText());
      assert.equal(await serverValue('e2', 'Content'), 'Concurrent');
    } finally {
      sync.beforeUpdate = undefined;
      frame.close();
      page.close();
    }
  });

  it('starts a new server when the designer\'s server crashes, and Reload Designer works on it', async () => {
    await vscode.commands.executeCommand('vscode.openWith', file, 'wpfnt.designer');
    const crashed = designer.server;
    const documentBefore = designer.documentId;
    assert.ok(crashed.pid, 'the server has a process id');
    probe.close();
    process.kill(crashed.pid!, 'SIGKILL');
    await crashed.exited;
    // A new server starts and the page loads the document again on it.
    await until('the designer to open the document on a new server', () => designer.server !== crashed && designer.documentId !== undefined && designer.sync !== undefined && designer.rpc?.isOpen ? true : undefined, 90_000);
    assert.notEqual(designer.server.port, crashed.port);
    assert.equal(designer.serverExited, false);
    assert.ok(documentBefore !== undefined);
    assert.ok(api.logLines.some(l => l.includes('The designer server stopped: starting a new one.')));
    assert.equal(await vscode.commands.executeCommand<boolean>('wpfnt.designer.reload'), true);
    probe = await RpcClient.connect(designer.server.port, designer.server.token);
    await probe.request('document/attach', { documentId: designer.documentId });
    const outline = await probe.request<{ nodes: { typeName: string }[] }>('document/outline', { documentId: designer.documentId });
    assert.ok(outline.nodes.length > 0);
  }).timeout(150_000);
});
