// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { HostKind } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';
import { openCode, type CodeLocation } from './host';

/**
 * Shows a read-only text (standalone mode's View Source and View Code): one row per line with its number, the given
 * line marked and scrolled to. Reuses one dialog (`#source-dialog`).
 */
export function showTextDialog(path: string, text: string, line?: number): void {
  let dialog = document.getElementById('source-dialog') as HTMLDialogElement | null;
  if (!dialog) {
    dialog = document.createElement('dialog');
    dialog.id = 'source-dialog';
    const header = document.createElement('header');
    const title = document.createElement('span');
    const close = document.createElement('button');
    close.type = 'button';
    close.textContent = 'Close';
    close.addEventListener('click', () => dialog!.close());
    header.append(title, close);
    const pre = document.createElement('pre');
    pre.id = 'source-text';
    dialog.append(header, pre);
    document.body.append(dialog);
  }

  dialog.querySelector('header span')!.textContent = path;
  dialog.dataset.path = path;
  const pre = dialog.querySelector('#source-text')!;
  pre.replaceChildren(...text.split(/\r?\n/).map((content, i) => {
    const row = document.createElement('span');
    row.className = 'source-line';
    row.dataset.line = String(i + 1);
    if (i + 1 === line) row.classList.add('marked');
    row.textContent = content === '' ? ' ' : content;
    return row;
  }));
  if (!dialog.open) dialog.showModal();
  if (line) pre.querySelector(`.source-line[data-line="${line}"]`)?.scrollIntoView({ block: 'center' });
}

/**
 * Opens a document's code-behind (Phase 16q): at a handler when one is named (else at the class). In an IDE the host
 * opens its code editor there (`openCode`); standalone shows the file read-only, as View Source does.
 */
export async function viewCode(connection: DesignerConnection, documentId: number, host: HostKind, handler?: string): Promise<CodeLocation> {
  const standalone = host === 'standalone';
  const located = await connection.request('code/locate', { documentId, ...(handler ? { handler } : {}), ...(standalone ? { includeText: true } : {}) });
  const location: CodeLocation = { path: located.path, line: located.line, column: located.column };
  if (standalone) showTextDialog(located.path, located.text ?? '', located.line);
  else openCode(location);
  return location;
}
