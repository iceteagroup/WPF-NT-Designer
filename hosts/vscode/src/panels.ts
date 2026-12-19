// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import * as vscode from 'vscode';
import { revealSource, type Designer, type DesignerEditorProvider } from './designer';
import { clientHtml, clientOptions, webSocketOrigin } from './webview';

export type PanelKind = 'properties' | 'outline' | 'toolbox' | 'data' | 'resources';

/**
 * The property grid, document outline, toolbox, data and resources (Phase 16s) panels as VS Code webview views (Phase 9a): each is a panel page
 * of the web client attached to the active designer's document, so selection and edits stay in sync with it.
 */
export class PanelViewProvider implements vscode.WebviewViewProvider {
  private view: vscode.WebviewView | undefined;
  // The document shown: its server's port and its id there (ids are per server; Phase 15h).
  private shown: string | undefined;

  /** The document the view is attached to, as the client reported it (for tests). */
  attached: number | undefined;

  /** How many controls Choose Toolbox Items listed when it last opened in this view (for tests; Phase 16o). */
  chooseItemsListed: number | undefined;

  constructor(readonly kind: PanelKind, private readonly clientRoot: vscode.Uri, private readonly designers: DesignerEditorProvider) {
    designers.onDidChangeActive(d => void this.show(d));
  }

  /** Whether the view is on screen now. */
  get visible(): boolean {
    return this.view?.visible ?? false;
  }

  resolveWebviewView(view: vscode.WebviewView): void {
    this.view = view;
    this.shown = undefined;
    view.webview.options = clientOptions(this.clientRoot);
    view.webview.onDidReceiveMessage(async (message: { type: string; documentId?: number; count?: number; path?: unknown; line?: unknown; column?: unknown; itemId?: unknown; screenX?: unknown; screenY?: unknown }) => {
      if (message.type === 'attached') this.attached = message.documentId;
      else if (message.type === 'toolboxDrop' && typeof message.itemId === 'string' && typeof message.screenX === 'number' && typeof message.screenY === 'number') {
        // A toolbox item's drag ended: VS Code gives no webview's drag to another, so each designer on screen hears
        // where it ended, and the one under that point drops the item there.
        const drop = { type: 'toolboxDrop', itemId: message.itemId, screenX: message.screenX, screenY: message.screenY };
        await Promise.all(this.designers.all.filter(d => d.panel.visible).map(d => d.panel.webview.postMessage(drop)));
      }
      else if (message.type === 'chooseItemsOpened') this.chooseItemsListed = message.count;
      else if ((message.type === 'reveal' || message.type === 'openCode') && typeof message.path === 'string') {
        // The property grid's Go To Source and Edit Resource (Phase 16n); the events tab's new handler (openCode; Phase 16q).
        const number = (value: unknown): number | undefined => (typeof value === 'number' && Number.isInteger(value) && value > 0 ? value : undefined);
        await revealSource(message.path, number(message.line), number(message.column));
      }
    });
    view.onDidDispose(() => {
      this.view = undefined;
      this.attached = undefined;
    });
    void this.show(this.designers.active);
  }

  /** Opens Choose Toolbox Items in the view's page (the toolbox view's title menu; Phase 16o). */
  async chooseItems(): Promise<boolean> {
    if (!this.view || this.attached === undefined) return false;
    this.chooseItemsListed = undefined;
    return this.view.webview.postMessage({ type: 'chooseToolboxItems' });
  }

  private async show(designer: Designer | undefined): Promise<void> {
    const view = this.view;
    if (!view) return;
    if (!designer) {
      // The active designer closed (also with its folder or solution): its outline and properties go with it.
      this.shown = undefined;
      this.attached = undefined;
      view.webview.html = placeholderHtml();
      return;
    }

    if (!designer.documentId) {
      // A designer whose document is not open yet: the panel shown stays until it is.
      if (this.shown === undefined) view.webview.html = placeholderHtml();
      return;
    }

    const key = `${designer.server.port}/${designer.documentId}`;
    if (this.shown === key) return;
    this.shown = key;
    this.attached = undefined;
    const origin = await webSocketOrigin(designer.server);
    // The designer closed (or another came in front) meanwhile.
    if (this.shown !== key) return;
    view.webview.html = clientHtml(view.webview, this.clientRoot, origin, designer.server, { panel: this.kind, document: designer.documentId });
  }
}

function placeholderHtml(): string {
  return `<!doctype html><html><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'"></head>
<body style="font-family: var(--vscode-font-family); color: var(--vscode-descriptionForeground); padding: 8px">Open a XAML file in the WPF NT Designer.</body></html>`;
}
