// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { describe, expect, it } from 'vitest';
import type { DocumentOutlineResult } from '../../protocol-ts/src/protocol';
import { readOutline } from '../src/outlineread';

/** A connection whose requests the test answers one by one. */
function fakeConnection() {
  const calls: { params: unknown; resolve: (r: unknown) => void; reject: (e: unknown) => void }[] = [];
  const connection = {
    request: (_method: string, params: unknown) => new Promise((resolve, reject) => calls.push({ params, resolve, reject })),
  } as unknown as Parameters<typeof readOutline>[0];
  return { connection, calls };
}

const outline = (name: string) => ({ nodes: [{ id: name }] }) as unknown as DocumentOutlineResult;
const settle = () => new Promise(resolve => setTimeout(resolve, 0));

describe('readOutline', () => {
  it('shares the reads of a burst: one runs, one more follows for everyone who asked meanwhile', async () => {
    const { connection, calls } = fakeConnection();
    const first = readOutline(connection, 1);
    const later = Array.from({ length: 40 }, () => readOutline(connection, 1));
    expect(calls).toHaveLength(1);

    calls[0]!.resolve(outline('old'));
    expect(await first).toEqual(outline('old'));
    await settle();
    expect(calls).toHaveLength(2);

    calls[1]!.resolve(outline('new'));
    for (const read of later) expect(await read).toEqual(outline('new'));
    expect(calls).toHaveLength(2);
  });

  it('keeps documents apart', () => {
    const { connection, calls } = fakeConnection();
    void readOutline(connection, 1);
    void readOutline(connection, 2);
    expect(calls.map(c => c.params)).toEqual([{ documentId: 1 }, { documentId: 2 }]);
  });

  it('passes an error on, and the next read starts fresh', async () => {
    const { connection, calls } = fakeConnection();
    const read = readOutline(connection, 1);
    calls[0]!.reject(new Error('No document 1.'));
    await expect(read).rejects.toThrow('No document 1.');
    void readOutline(connection, 1);
    expect(calls).toHaveLength(2);
  });
});
