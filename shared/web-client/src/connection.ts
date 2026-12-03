// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import {
  Methods,
  type ClientNotifications,
  type Requests,
  type ServerNotifications,
} from '../../protocol-ts/src/protocol';
import { decodeFrame, type Frame } from '../../protocol-ts/src/frames';
import { encodeNotification, encodeRequest, parseMessage, type RpcError } from '../../protocol-ts/src/jsonrpc';
import { validate } from '../../protocol-ts/src/validate';

/** The part of the DOM WebSocket the connection uses (replaced by a fake in tests). */
export interface SocketLike {
  binaryType: string;
  readonly readyState: number;
  onopen: ((ev: unknown) => void) | null;
  onmessage: ((ev: { data: unknown }) => void) | null;
  onclose: ((ev: { code: number; reason: string }) => void) | null;
  onerror: ((ev: unknown) => void) | null;
  send(data: string): void;
  close(code?: number, reason?: string): void;
}

/** A JSON-RPC error returned by the server. */
export class RpcRequestError extends Error {
  readonly code: number;
  readonly data: unknown;

  constructor(error: RpcError) {
    super(error.message);
    this.name = 'RpcRequestError';
    this.code = error.code;
    this.data = error.data;
  }
}

/** The connection was closed or lost. */
export class ConnectionClosedError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'ConnectionClosedError';
  }
}

interface Pending {
  method: keyof Requests;
  resolve: (value: unknown) => void;
  reject: (reason: unknown) => void;
}

type NotificationHandler = (params: unknown) => void;

/**
 * A JSON-RPC 2.0 connection to the designer server over one WebSocket. Text messages are JSON-RPC, binary
 * messages are frames. Results and notifications are checked against the generated schema, so a contract
 * mismatch fails loudly instead of corrupting state.
 */
export class DesignerConnection {
  private nextId = 1;
  private readonly pending = new Map<number, Pending>();
  private readonly notificationHandlers = new Map<string, NotificationHandler[]>();
  private frameHandler: ((frame: Frame) => void) | undefined;
  private closeHandler: ((code: number, reason: string) => void) | undefined;
  private closed = false;

  private constructor(private readonly socket: SocketLike) {
    socket.binaryType = 'arraybuffer';
    socket.onmessage = ev => this.receive(ev.data);
    socket.onclose = ev => this.onClosed(ev.code, ev.reason);
  }

  /** Opens a connection; rejects when the socket cannot be opened (refused, wrong token). */
  static connect(url: string, createSocket: (url: string) => SocketLike = u => new WebSocket(u) as unknown as SocketLike): Promise<DesignerConnection> {
    return new Promise((resolve, reject) => {
      const socket = createSocket(url);
      socket.onopen = () => {
        socket.onerror = null;
        resolve(new DesignerConnection(socket));
      };
      socket.onerror = () => reject(new ConnectionClosedError('Could not connect to the designer server (it is not running, or the session token was refused).'));
      socket.onclose = ev => reject(new ConnectionClosedError(`Could not connect to the designer server (closed with code ${ev.code}).`));
    });
  }

  /** Sends a request and resolves with its validated result. */
  request<M extends keyof Requests>(method: M, params: Requests[M]['params']): Promise<Requests[M]['result']> {
    if (this.closed) return Promise.reject(new ConnectionClosedError('The connection is closed.'));
    const id = this.nextId++;
    return new Promise<Requests[M]['result']>((resolve, reject) => {
      this.pending.set(id, { method, resolve: resolve as (value: unknown) => void, reject });
      this.socket.send(encodeRequest(id, method, params));
    });
  }

  /** Sends a notification. */
  notify<M extends keyof ClientNotifications>(method: M, params: ClientNotifications[M]): void {
    if (!this.closed) this.socket.send(encodeNotification(method, params));
  }

  /** Registers a handler for a server notification. */
  onNotification<M extends keyof ServerNotifications>(method: M, handler: (params: ServerNotifications[M]) => void): void {
    const handlers = this.notificationHandlers.get(method) ?? [];
    handlers.push(handler as NotificationHandler);
    this.notificationHandlers.set(method, handlers);
  }

  /** Registers the handler for binary frames. */
  onFrame(handler: (frame: Frame) => void): void {
    this.frameHandler = handler;
  }

  /** Registers a handler called once when the connection closes. */
  onClose(handler: (code: number, reason: string) => void): void {
    this.closeHandler = handler;
  }

  close(): void {
    this.socket.close(1000, 'Closed by the client.');
  }

  private receive(data: unknown): void {
    if (data instanceof ArrayBuffer) {
      try {
        const frame = decodeFrame(new Uint8Array(data));
        this.frameHandler?.(frame);
      } catch (e) {
        console.error('Invalid frame from the designer server:', e);
      }
      return;
    }

    if (typeof data !== 'string') return;
    const message = parseMessage(data);
    switch (message.type) {
      case 'response': {
        const pending = typeof message.id === 'number' ? this.pending.get(message.id) : undefined;
        if (pending === undefined) {
          console.error('Response for an unknown request id:', message.id);
          return;
        }

        this.pending.delete(message.id as number);
        if (message.error !== undefined) {
          pending.reject(new RpcRequestError(message.error));
          return;
        }

        const problems = validate(Methods[pending.method].result, message.result);
        if (problems.length > 0) {
          pending.reject(new Error(`Invalid result for ${pending.method}: ${problems.join('; ')}`));
          return;
        }

        pending.resolve(message.result);
        return;
      }
      case 'notification': {
        const method = Methods[message.method as keyof typeof Methods] as { kind: string; params: string } | undefined;
        if (method?.kind !== 'serverNotification') {
          console.error('Unknown notification from the designer server:', message.method);
          return;
        }

        const problems = validate(method.params, message.params);
        if (problems.length > 0) {
          console.error(`Invalid ${message.method} notification: ${problems.join('; ')}`);
          return;
        }

        for (const handler of this.notificationHandlers.get(message.method) ?? []) handler(message.params);
        return;
      }
      case 'request':
        // The server sends no requests in this protocol version.
        console.error('Unexpected request from the designer server:', message.method);
        return;
      case 'invalid':
        console.error('Invalid message from the designer server:', message.reason);
        return;
    }
  }

  private onClosed(code: number, reason: string): void {
    this.closed = true;
    const error = new ConnectionClosedError(`The designer server closed the connection (code ${code}${reason ? `: ${reason}` : ''}).`);
    for (const pending of this.pending.values()) pending.reject(error);
    this.pending.clear();
    this.closeHandler?.(code, reason);
  }
}
