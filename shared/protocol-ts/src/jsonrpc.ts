// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

// JSON-RPC 2.0 messages. Members are written in the order jsonrpc, id, method, params, result, error, matching the
// server's RpcCodec, so both sides produce identical text for identical messages.

export type RpcId = number | string | null;

export interface RpcError {
  code: number;
  message: string;
  data?: unknown;
}

export type RpcIncoming =
  | { type: 'request'; id: number | string; method: string; params?: unknown }
  | { type: 'notification'; method: string; params?: unknown }
  | { type: 'response'; id: RpcId; result?: unknown; error?: RpcError }
  | { type: 'invalid'; reason: string };

export function encodeRequest(id: number, method: string, params?: unknown): string {
  return JSON.stringify(params === undefined ? { jsonrpc: '2.0', id, method } : { jsonrpc: '2.0', id, method, params });
}

export function encodeNotification(method: string, params?: unknown): string {
  return JSON.stringify(params === undefined ? { jsonrpc: '2.0', method } : { jsonrpc: '2.0', method, params });
}

export function encodeResult(id: number | string, result: unknown): string {
  return JSON.stringify({ jsonrpc: '2.0', id, result });
}

export function encodeError(id: RpcId, error: RpcError): string {
  const e = error.data === undefined
    ? { code: error.code, message: error.message }
    : { code: error.code, message: error.message, data: error.data };
  return JSON.stringify({ jsonrpc: '2.0', id, error: e });
}

/** Parses one message; never throws for bad input. */
export function parseMessage(text: string): RpcIncoming {
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch {
    return { type: 'invalid', reason: 'not valid JSON' };
  }

  if (typeof value !== 'object' || value === null || Array.isArray(value)) {
    return { type: 'invalid', reason: 'not a JSON-RPC object' };
  }

  const m = value as Record<string, unknown>;
  if (m.jsonrpc !== '2.0') return { type: 'invalid', reason: 'jsonrpc must be "2.0"' };
  const id = m.id;
  if (id !== undefined && id !== null && typeof id !== 'number' && typeof id !== 'string') {
    return { type: 'invalid', reason: 'id must be a number, a string or null' };
  }

  if (typeof m.method === 'string' && m.method.length > 0) {
    if (id === undefined) return { type: 'notification', method: m.method, params: m.params };
    if (id === null) return { type: 'invalid', reason: 'a request id cannot be null' };
    return { type: 'request', id, method: m.method, params: m.params };
  }

  const hasResult = 'result' in m;
  const hasError = 'error' in m;
  if (id === undefined || hasResult === hasError) {
    return { type: 'invalid', reason: 'a response needs an id and exactly one of result and error' };
  }

  if (hasResult) return { type: 'response', id, result: m.result };
  const e = m.error as Record<string, unknown> | null;
  if (typeof e !== 'object' || e === null || !Number.isInteger(e.code) || typeof e.message !== 'string') {
    return { type: 'invalid', reason: 'error must have an integer code and a string message' };
  }

  const error: RpcError = e.data === undefined
    ? { code: e.code as number, message: e.message }
    : { code: e.code as number, message: e.message, data: e.data };
  return { type: 'response', id, error };
}
