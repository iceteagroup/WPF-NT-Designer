// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it, vi } from 'vitest';
import { encodeFrame, FrameCompression, FrameFlags } from '../../protocol-ts/src/frames';
import { ConnectionClosedError, DesignerConnection, RpcRequestError, type SocketLike } from '../src/connection';

class FakeSocket implements SocketLike {
  binaryType = 'blob';
  readyState = 0;
  onopen: ((ev: unknown) => void) | null = null;
  onmessage: ((ev: { data: unknown }) => void) | null = null;
  onclose: ((ev: { code: number; reason: string }) => void) | null = null;
  onerror: ((ev: unknown) => void) | null = null;
  readonly sent: string[] = [];

  send(data: string): void {
    this.sent.push(data);
  }

  close(code = 1000, reason = ''): void {
    this.onclose?.({ code, reason });
  }

  open(): void {
    this.readyState = 1;
    this.onopen?.({});
  }

  receive(data: unknown): void {
    this.onmessage?.({ data });
  }
}

async function connected(): Promise<{ socket: FakeSocket; connection: DesignerConnection }> {
  const socket = new FakeSocket();
  const promise = DesignerConnection.connect('ws://test', () => socket);
  socket.open();
  return { socket, connection: await promise };
}

const initializeParams = { protocolVersion: 1, dpr: 1, theme: 'light', host: 'standalone' } as const;

describe('DesignerConnection', () => {
  it('sends requests and resolves validated results', async () => {
    const { socket, connection } = await connected();
    expect(socket.binaryType).toBe('arraybuffer');
    const result = connection.request('session/initialize', initializeParams);
    expect(socket.sent).toEqual(['{"jsonrpc":"2.0","id":1,"method":"session/initialize","params":{"protocolVersion":1,"dpr":1,"theme":"light","host":"standalone"}}']);
    socket.receive('{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1,"serverVersion":"0.1.0","sessionId":"abc"}}');
    await expect(result).resolves.toEqual({ protocolVersion: 1, serverVersion: '0.1.0', sessionId: 'abc' });
  });

  it('rejects with the server error', async () => {
    const { socket, connection } = await connected();
    const result = connection.request('session/initialize', initializeParams);
    socket.receive('{"jsonrpc":"2.0","id":1,"error":{"code":-32001,"message":"Protocol version mismatch."}}');
    await expect(result).rejects.toMatchObject({ name: 'RpcRequestError', code: -32001, message: 'Protocol version mismatch.' });
    await expect(result).rejects.toBeInstanceOf(RpcRequestError);
  });

  it('rejects results that break the contract', async () => {
    const { socket, connection } = await connected();
    const result = connection.request('session/initialize', initializeParams);
    socket.receive('{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"1"}}');
    await expect(result).rejects.toThrow(/Invalid result for session\/initialize/);
  });

  it('matches responses to requests by id', async () => {
    const { socket, connection } = await connected();
    const first = connection.request('undo', { documentId: 1 });
    const second = connection.request('redo', { documentId: 1 });
    socket.receive('{"jsonrpc":"2.0","id":2,"result":{}}');
    socket.receive('{"jsonrpc":"2.0","id":1,"error":{"code":-32601,"message":"not yet"}}');
    await expect(second).resolves.toEqual({});
    await expect(first).rejects.toMatchObject({ code: -32601 });
  });

  it('dispatches valid server notifications and drops invalid ones', async () => {
    const { socket, connection } = await connected();
    const handler = vi.fn();
    const error = vi.spyOn(console, 'error').mockImplementation(() => {});
    connection.onNotification('document/dirtyChanged', handler);
    socket.receive('{"jsonrpc":"2.0","method":"document/dirtyChanged","params":{"documentId":1,"isDirty":true}}');
    socket.receive('{"jsonrpc":"2.0","method":"document/dirtyChanged","params":{"documentId":1}}');
    socket.receive('{"jsonrpc":"2.0","method":"frame/ack","params":{"documentId":1,"seq":1}}');
    expect(handler).toHaveBeenCalledTimes(1);
    expect(handler).toHaveBeenCalledWith({ documentId: 1, isDirty: true });
    expect(error).toHaveBeenCalledTimes(2);
    error.mockRestore();
  });

  it('sends notifications', async () => {
    const { socket, connection } = await connected();
    connection.notify('frame/ack', { documentId: 1, seq: 42 });
    expect(socket.sent).toEqual(['{"jsonrpc":"2.0","method":"frame/ack","params":{"documentId":1,"seq":42}}']);
  });

  it('decodes binary frames', async () => {
    const { socket, connection } = await connected();
    const handler = vi.fn();
    connection.onFrame(handler);
    const bytes = encodeFrame(
      { flags: FrameFlags.fullFrame, documentId: 1, frameSeq: 9, scale: 2, viewportX: 0, viewportY: 0, viewportWidth: 1, viewportHeight: 1, compression: FrameCompression.none },
      [{ x: 0, y: 0, width: 1, height: 1, payload: new Uint8Array([1, 2, 3, 255]) }]);
    socket.receive(bytes.buffer);
    expect(handler).toHaveBeenCalledOnce();
    expect(handler.mock.calls[0]![0].header.frameSeq).toBe(9);
  });

  it('rejects pending requests when the connection closes', async () => {
    const { socket, connection } = await connected();
    const onClose = vi.fn();
    connection.onClose(onClose);
    const result = connection.request('undo', { documentId: 1 });
    socket.close(1011, 'server error');
    await expect(result).rejects.toBeInstanceOf(ConnectionClosedError);
    expect(onClose).toHaveBeenCalledWith(1011, 'server error');
    await expect(connection.request('undo', { documentId: 1 })).rejects.toBeInstanceOf(ConnectionClosedError);
  });

  it('fails to connect when the socket is refused', async () => {
    const socket = new FakeSocket();
    const promise = DesignerConnection.connect('ws://test', () => socket);
    socket.onerror?.({});
    await expect(promise).rejects.toBeInstanceOf(ConnectionClosedError);
  });
});
