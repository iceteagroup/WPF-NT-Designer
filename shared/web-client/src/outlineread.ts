// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { DocumentOutlineResult } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';

// The document's outline (document/outline), read once for the parts of a page that show it. Each source change made
// the designer page and each tool-window panel read it again on their own, one request per change: a burst of changes
// (an MCP tool's edits, typing in the XAML, an undo of many steps) queued them on the connection behind the edits, and
// the outline lagged behind. Now at most one read runs per document and at most one more waits behind it: whoever asks
// while one runs shares the next, which starts after the ask and so sees every change before it.

interface Reads {
  running: Promise<DocumentOutlineResult> | null;
  next: Promise<DocumentOutlineResult> | null;
}

type OutlineSource = Pick<DesignerConnection, 'request'>;

const reads = new WeakMap<OutlineSource, Map<number, Reads>>();

/** Reads the document's outline, sharing a read with the other parts of the page (see above). */
export function readOutline(connection: OutlineSource, documentId: number): Promise<DocumentOutlineResult> {
  let byDocument = reads.get(connection);
  if (!byDocument) {
    byDocument = new Map();
    reads.set(connection, byDocument);
  }

  let state = byDocument.get(documentId);
  if (!state) {
    state = { running: null, next: null };
    byDocument.set(documentId, state);
  }

  const s = state;
  const start = (): Promise<DocumentOutlineResult> => {
    const read = connection.request('document/outline', { documentId });
    s.running = read;
    const done = (): void => {
      if (s.running === read) s.running = null;
    };
    read.then(done, done);
    return read;
  };

  if (!s.running) return start();

  // One runs: it may have started before the change the caller heard of. The callers share the read after it.
  s.next ??= s.running.then(() => undefined, () => undefined).then(() => {
    s.next = null;
    return start();
  });
  return s.next;
}
