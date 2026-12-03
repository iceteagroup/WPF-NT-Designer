// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import WebSocket from 'ws';

/** A JSON-RPC error answered by the designer server. */
export class RpcError extends Error {
  constructor(readonly code: number, message: string) {
    super(message);
  }
}

type Handler = (params: unknown) => void;
type RequestHandler = (params: unknown) => Promise<unknown>;

/** Options of a connection. */
export interface ConnectOptions {
  /**
   * This connection edits the buffers of other files for the server (Phase 16g): it answers `host/readFile` and
   * `host/editFile`. Only the connection that keeps a designer document's buffer in sync declares it.
   */
  hostEditsFiles?: boolean;
}

/**
 * The extension's own connection to the designer server (text messages only; it never opens a surface, so it gets no
 * frames). Used to keep the VS Code buffer in sync with a document the designer webview opened.
 */
export class RpcClient {
  private nextId = 1;
  private readonly pending = new Map<number, { resolve(value: unknown): void; reject(error: Error): void }>();
  private readonly handlers = new Map<string, Handler[]>();
  private readonly requestHandlers = new Map<string, RequestHandler>();
  private closedError: Error | undefined;

  private constructor(private readonly socket: WebSocket) {
    socket.on('message', (data, isBinary) => {
      if (!isBinary) this.receive(data.toString());
    });
    socket.on('close', (code, reason) => {
      this.closedError = new Error(`The designer server closed the connection (${code}${reason.length ? `: ${reason.toString()}` : ''}).`);
      for (const p of this.pending.values()) p.reject(this.closedError);
      this.pending.clear();
      for (const h of this.handlers.get('$closed') ?? []) h(undefined);
    });
  }

  /** Connects to `ws://127.0.0.1:<port>` with the session token and initializes the session. */
  static async connect(port: number, token: string, theme: 'light' | 'dark' | 'highContrast' = 'light', options: ConnectOptions = {}): Promise<RpcClient> {
    const socket = new WebSocket(`ws://127.0.0.1:${port}/ws?token=${encodeURIComponent(token)}`);
    await new Promise<void>((resolve, reject) => {
      socket.once('open', () => resolve());
      socket.once('error', reject);
    });
    const client = new RpcClient(socket);
    await client.request('session/initialize', { protocolVersion: 1, dpr: 1, theme, host: 'vscode', ...(options.hostEditsFiles ? { hostEditsFiles: true } : {}) });
    return client;
  }

  request<T = unknown>(method: string, params: unknown): Promise<T> {
    if (this.closedError) return Promise.reject(this.closedError);
    const id = this.nextId++;
    return new Promise<T>((resolve, reject) => {
      this.pending.set(id, { resolve: v => resolve(v as T), reject });
      this.socket.send(JSON.stringify({ jsonrpc: '2.0', id, method, params }));
    });
  }

  /** Sends a notification (no answer; Phase 16r's `log/subscribe`). */
  notify(method: string, params: unknown): void {
    if (this.isOpen) this.socket.send(JSON.stringify({ jsonrpc: '2.0', method, params }));
  }

  /** Listens to a server notification; `$closed` fires when the connection closes. */
  on(method: string, handler: Handler): void {
    const list = this.handlers.get(method) ?? [];
    list.push(handler);
    this.handlers.set(method, list);
  }

  /** Answers a server request (Phase 16g): the handler's result, or its error as a JSON-RPC error. */
  onRequest(method: string, handler: RequestHandler): void {
    this.requestHandlers.set(method, handler);
  }

  get isOpen(): boolean {
    return this.closedError === undefined && this.socket.readyState === WebSocket.OPEN;
  }

  close(): void {
    this.socket.close(1000, 'Closed by the extension.');
  }

  private async answer(id: number, method: string, params: unknown): Promise<void> {
    const handler = this.requestHandlers.get(method);
    let reply: object;
    if (!handler) {
      reply = { jsonrpc: '2.0', id, error: { code: -32601, message: `The extension does not answer '${method}'.` } };
    } else {
      try {
        reply = { jsonrpc: '2.0', id, result: (await handler(params)) ?? {} };
      } catch (e) {
        reply = { jsonrpc: '2.0', id, error: { code: -32603, message: e instanceof Error ? e.message : String(e) } };
      }
    }

    if (this.isOpen) this.socket.send(JSON.stringify(reply));
  }

  private receive(text: string): void {
    let message: { id?: number; method?: string; params?: unknown; result?: unknown; error?: { code: number; message: string } };
    try {
      message = JSON.parse(text);
    } catch {
      return;
    }

    if (message.method && message.id !== undefined) {
      void this.answer(message.id, message.method, message.params);
      return;
    }

    if (message.method) {
      for (const h of this.handlers.get(message.method) ?? []) h(message.params);
      return;
    }

    if (typeof message.id !== 'number') return;
    const p = this.pending.get(message.id);
    if (!p) return;
    this.pending.delete(message.id);
    if (message.error) p.reject(new RpcError(message.error.code, message.error.message));
    else p.resolve(message.result);
  }
}
