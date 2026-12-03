// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { readFileSync } from 'node:fs';
import * as vscode from 'vscode';
import type { DesignerServer } from './server';

/** What the web client needs from its page (shared/web-client/src/host.ts, HostConfig). */
export interface ClientConfig {
  file?: string;
  /** A template of the file to edit right away (its key; Phase 15h). */
  template?: string;
  panel?: 'properties' | 'outline' | 'toolbox' | 'data' | 'resources';
  document?: number;
}

/**
 * The WebSocket origin of a server as the webview reaches it. The webview runs on the user's machine and the server
 * next to the extension, which can be remote (SSH, WSL, containers): asExternalUri forwards the port when needed.
 */
export async function webSocketOrigin(server: DesignerServer): Promise<string> {
  const external = await vscode.env.asExternalUri(vscode.Uri.parse(`http://127.0.0.1:${server.port}`));
  const scheme = external.scheme === 'https' ? 'wss' : 'ws';
  return `${scheme}://${external.authority}`;
}

/**
 * The client's index.html for a webview: its files from media/client, a content security policy that allows only
 * them, the server's WebSocket and the frame decoding worker (from a blob: URL), and the host configuration as JSON.
 */
export function clientHtml(webview: vscode.Webview, clientRoot: vscode.Uri, origin: string, server: DesignerServer, config: ClientConfig): string {
  const index = readFileSync(vscode.Uri.joinPath(clientRoot, 'index.html').fsPath, 'utf8');
  const resource = (name: string) => webview.asWebviewUri(vscode.Uri.joinPath(clientRoot, name)).toString();
  const csp = [
    "default-src 'none'",
    `img-src ${webview.cspSource} data:`,
    `style-src ${webview.cspSource} 'unsafe-inline'`,
    `script-src ${webview.cspSource}`,
    // The frame decoding worker (Phase 16i): the webview serves the client's files from another origin than the page,
    // so the client fetches the worker's script and starts it from a blob: URL.
    'worker-src blob:',
    `connect-src ${origin} ${webview.cspSource}`,
  ].join('; ');
  const host = { url: origin, token: server.token, host: 'vscode', ...config };
  // JSON inside a script element: escape '<' so the text can never close the element.
  const json = JSON.stringify(host).replace(/</g, '\\u003c');
  return index
    .replace('href="styles.css"', `href="${resource('styles.css')}"`)
    .replace('src="main.js"', `src="${resource('main.js')}"`)
    .replace('<meta charset="utf-8">', `<meta charset="utf-8">\n  <meta http-equiv="Content-Security-Policy" content="${csp}">\n  <script type="application/json" id="designer-host">${json}</script>`);
}

/** Webview options for the client: scripts, and local files only from media/client. */
export function clientOptions(clientRoot: vscode.Uri): vscode.WebviewOptions {
  return { enableScripts: true, localResourceRoots: [clientRoot] };
}
