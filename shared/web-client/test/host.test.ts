// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import { currentHostTheme, handlerLocation, hostFromQuery, hostDropsAtScreenPoint, hostPassesDrags, hostReceivesKeys, ideOwnsHistory, onHostCommand, onHostEnterTemplate, onHostToolDrop, openCode, openCodeMessage, postToHost, readHostConfig, vscodeTheme, type HostMessage } from '../src/host';
import { viewCode } from '../src/code';
import type { DesignerConnection } from '../src/connection';

function page(json: string | undefined): Document {
  return { getElementById: (id: string) => (id === 'designer-host' && json !== undefined ? { textContent: json } : null) } as unknown as Document;
}

function body(...classes: string[]): HTMLElement {
  return { classList: { contains: (c: string) => classes.includes(c) } } as unknown as HTMLElement;
}

describe('host configuration', () => {
  it('is absent in standalone pages', () => {
    expect(readHostConfig(page(undefined))).toBeUndefined();
  });

  it('reads the configuration an IDE page carries', () => {
    const config = readHostConfig(page('{"url":"ws://127.0.0.1:5123","token":"t","host":"vscode","file":"/a/View.xaml"}'));
    expect(config).toEqual({ url: 'ws://127.0.0.1:5123', token: 't', host: 'vscode', file: '/a/View.xaml' });
  });

  it('rejects a configuration without url, token or host', () => {
    expect(() => readHostConfig(page('{"url":"ws://x","host":"vscode"}'))).toThrow(/url, token and host/);
  });

  it('leaves undo, redo and save to IDE hosts only', () => {
    expect(ideOwnsHistory('standalone')).toBe(false);
    expect(ideOwnsHistory('vscode')).toBe(true);
    expect(ideOwnsHistory('rider')).toBe(true);
  });

  it('sends undo, redo and save as messages where the webview keeps the keys', () => {
    expect(hostReceivesKeys('vscode')).toBe(true);
    expect(hostReceivesKeys('vs')).toBe(false);
    expect(hostReceivesKeys('rider')).toBe(false);
  });
});

describe('VS Code theme', () => {
  it('follows the body classes VS Code sets', () => {
    expect(vscodeTheme(body('vscode-light'))).toBe('light');
    expect(vscodeTheme(body('vscode-dark'))).toBe('dark');
    expect(vscodeTheme(body('vscode-high-contrast', 'vscode-dark'))).toBe('highContrast');
    expect(vscodeTheme(body('vscode-high-contrast-light'))).toBe('highContrast');
    expect(vscodeTheme(body())).toBeUndefined();
  });
});

describe('hosts that load the client from the server (Rider)', () => {
  it('read their kind and theme from the page URL', () => {
    expect(hostFromQuery(new URLSearchParams('token=t&host=rider&theme=dark'))).toEqual({ host: 'rider', theme: 'dark' });
    expect(hostFromQuery(new URLSearchParams('token=t'))).toEqual({ host: 'standalone' });
    expect(hostFromQuery(new URLSearchParams('token=t&host=rider&drags=pointer'))).toEqual({ host: 'rider', drags: 'pointer' });
    expect(hostFromQuery(new URLSearchParams('token=t&drags=yes'))).toEqual({ host: 'standalone' });
    expect(hostFromQuery(new URLSearchParams('token=t&host=vs&theme=light'))).toEqual({ host: 'vs', theme: 'light' });
    expect(hostFromQuery(new URLSearchParams('host=evil&theme=pink'))).toEqual({ host: 'standalone' });
  });

  it('queue messages until the host installs its bridge, then get them directly', () => {
    const g = globalThis as { designerHostBridge?: (m: HostMessage) => void; designerHostQueue?: HostMessage[] };
    postToHost({ type: 'opened', documentId: 1, path: '/a.xaml' });
    expect(g.designerHostQueue).toEqual([{ type: 'opened', documentId: 1, path: '/a.xaml' }]);
    const received: HostMessage[] = [];
    g.designerHostBridge = m => received.push(m);
    postToHost({ type: 'error', message: 'x' });
    expect(received).toEqual([{ type: 'error', message: 'x' }]);
    delete g.designerHostBridge;
    delete g.designerHostQueue;
  });

  it('post to WebView2 (Visual Studio) when chrome.webview is there', () => {
    const g = globalThis as { chrome?: { webview?: { postMessage(m: unknown): void } }; designerHostQueue?: HostMessage[] };
    const received: unknown[] = [];
    g.chrome = { webview: { postMessage: m => received.push(m) } };
    postToHost({ type: 'attached', documentId: 2, panel: 'outline' });
    expect(received).toEqual([{ type: 'attached', documentId: 2, panel: 'outline' }]);
    expect(g.designerHostQueue ?? []).toEqual([]);
    delete g.chrome;
  });

  it('take theme changes through designerHostApi', () => {
    const api = (globalThis as { designerHostApi?: { setTheme(t: string): void } }).designerHostApi!;
    api.setTheme('dark');
    expect(currentHostTheme()).toBe('dark');
    api.setTheme('nope');
    expect(currentHostTheme()).toBe('dark');
    api.setTheme('light');
    expect(currentHostTheme()).toBe('light');
  });

  it('carry toolbox drags themselves in Rider and VS Code, whose views keep their drags', () => {
    expect(hostPassesDrags('rider')).toBe(false);
    expect(hostPassesDrags('vs')).toBe(true);
    expect(hostPassesDrags('vscode')).toBe(false);
    expect(hostPassesDrags('standalone')).toBe(true);
    expect(hostDropsAtScreenPoint('vscode')).toBe(true);
    expect(hostDropsAtScreenPoint('rider')).toBe(false);
    expect(hostDropsAtScreenPoint('vs')).toBe(false);
  });

  it('run the IDE\'s layout commands through designerHostApi.runCommand, only the surface\'s alignment, size and order', () => {
    const api = (globalThis as { designerHostApi?: { runCommand(command: unknown): void } }).designerHostApi!;
    const run: string[] = [];
    onHostCommand(command => run.push(command));
    for (const command of ['align:left', 'size:both', 'order:front', 'delete', 'selectAll', 3, 'align:']) api.runCommand(command);
    expect(run).toEqual(['align:left', 'size:both', 'order:front']);
  });

  it('take toolbox drops through designerHostApi.dropTool', () => {
    const api = (globalThis as { designerHostApi?: { dropTool(id: unknown, x: unknown, y: unknown): boolean } }).designerHostApi!;
    expect(api.dropTool('Button', 10, 20)).toBe(false);
    const drops: [string, number, number][] = [];
    onHostToolDrop((id, x, y) => {
      drops.push([id, x, y]);
      return x < 100;
    });
    expect(api.dropTool('Button', 10, 20)).toBe(true);
    expect(api.dropTool('Button', 500, 20)).toBe(false);
    expect(api.dropTool(3, 10, 20)).toBe(false);
    expect(api.dropTool('Button', Number.NaN, 20)).toBe(false);
    expect(drops).toEqual([['Button', 10, 20], ['Button', 500, 20]]);
  });

  it('take a template to enter from the host (Phase 15h)', () => {
    const keys: string[] = [];
    onHostEnterTemplate(key => keys.push(key));
    const api = (globalThis as { designerHostApi?: { enterTemplate(key: unknown): void } }).designerHostApi!;
    api.enterTemplate('AppRound');
    api.enterTemplate(3);
    if (typeof window !== 'undefined') {
      window.dispatchEvent(new MessageEvent('message', { data: { type: 'enterTemplate', templateKey: 'Pill' } }));
      window.dispatchEvent(new MessageEvent('message', { data: { type: 'other', templateKey: 'Nope' } }));
    }

    expect(keys[0]).toBe('AppRound');
    expect(keys).not.toContain('Nope');
    expect(keys.every(k => typeof k === 'string')).toBe(true);
  });

  it('send openCode with the handler\'s line and column after a handler is created (Phase 16q)', () => {
    const g = globalThis as { designerHostBridge?: (m: HostMessage) => void };
    const received: HostMessage[] = [];
    g.designerHostBridge = m => received.push(m);
    // What event/create returned: the events tab opens the code there.
    openCode(handlerLocation({ codePath: '/p/View.xaml.cs', line: 13, column: 18 }));
    // A server without columns: the line's start.
    openCode(handlerLocation({ codePath: '/p/View.xaml.vb', line: 7 }));
    expect(received).toEqual([
      { type: 'openCode', path: '/p/View.xaml.cs', line: 13, column: 18 },
      { type: 'openCode', path: '/p/View.xaml.vb', line: 7, column: 1 },
    ]);
    expect(openCodeMessage({ path: '/a.cs', line: 2, column: 5 })).toEqual({ type: 'openCode', path: '/a.cs', line: 2, column: 5 });
    delete g.designerHostBridge;
  });

  it('send openCode for View Code at the place code/locate finds, without asking for the text in an IDE (Phase 16q)', async () => {
    const g = globalThis as { designerHostBridge?: (m: HostMessage) => void };
    const received: HostMessage[] = [];
    g.designerHostBridge = m => received.push(m);
    const asked: unknown[] = [];
    const connection = {
      request: async (method: string, params: unknown) => {
        asked.push([method, params]);
        return { path: '/p/View.xaml.cs', line: 21, column: 22 };
      },
    } as unknown as DesignerConnection;
    const at = await viewCode(connection, 4, 'vscode', 'ok_Click');
    expect(asked).toEqual([['code/locate', { documentId: 4, handler: 'ok_Click' }]]);
    expect(at).toEqual({ path: '/p/View.xaml.cs', line: 21, column: 22 });
    expect(received).toEqual([{ type: 'openCode', path: '/p/View.xaml.cs', line: 21, column: 22 }]);
    delete g.designerHostBridge;
  });
});
