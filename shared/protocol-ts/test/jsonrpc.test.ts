// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import { RpcErrorCodes, type InitializeParams } from '../src/protocol';
import { encodeError, encodeNotification, encodeRequest, encodeResult, parseMessage } from '../src/jsonrpc';

const fixture = (name: string) => readFileSync(join(__dirname, '..', 'fixtures', 'jsonrpc', name), 'utf8');

describe('JSON-RPC encoding matches the server byte for byte', () => {
  it('request', () => {
    const params: InitializeParams = { protocolVersion: 1, dpr: 2, theme: 'dark', host: 'standalone' };
    expect(encodeRequest(7, 'session/initialize', params)).toBe(fixture('request.json'));
  });

  it('notification', () => {
    expect(encodeNotification('frame/ack', { documentId: 1, seq: 42 })).toBe(fixture('notification.json'));
  });

  it('result', () => {
    expect(encodeResult(7, { protocolVersion: 1, serverVersion: '1.0.0', sessionId: 's1' })).toBe(fixture('result.json'));
  });

  it('errors', () => {
    expect(encodeError(7, { code: RpcErrorCodes.protocolVersionMismatch, message: 'Protocol version mismatch.' }))
      .toBe(fixture('error.json'));
    expect(encodeError(null, { code: RpcErrorCodes.parseError, message: 'The message is not valid JSON.', data: { offset: 3 } }))
      .toBe(fixture('error-null-id.json'));
  });
});

describe('parseMessage', () => {
  it('parses every fixture', () => {
    expect(parseMessage(fixture('request.json'))).toMatchObject({ type: 'request', id: 7, method: 'session/initialize' });
    expect(parseMessage(fixture('notification.json'))).toMatchObject({ type: 'notification', method: 'frame/ack' });
    expect(parseMessage(fixture('result.json'))).toMatchObject({ type: 'response', id: 7, result: { sessionId: 's1' } });
    expect(parseMessage(fixture('error.json'))).toMatchObject({ type: 'response', id: 7, error: { code: -32001 } });
    expect(parseMessage(fixture('error-null-id.json'))).toMatchObject({ type: 'response', id: null, error: { data: { offset: 3 } } });
  });

  it.each([
    ['not json'],
    ['[]'],
    ['{"id":1,"method":"undo"}'],
    ['{"jsonrpc":"2.0","id":{},"method":"undo"}'],
    ['{"jsonrpc":"2.0","id":1}'],
    ['{"jsonrpc":"2.0","id":1,"result":{},"error":{"code":1,"message":"x"}}'],
    ['{"jsonrpc":"2.0","id":1,"error":{"code":"x","message":"x"}}'],
  ])('rejects %s', text => {
    expect(parseMessage(text).type).toBe('invalid');
  });
});
