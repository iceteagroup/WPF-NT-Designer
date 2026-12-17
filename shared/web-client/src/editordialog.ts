// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { EditorTheme } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';
import { editorColors, StreamedSurface } from './streamedsurface';

/**
 * A property editor from a design assembly: a streamed surface shown in a dialog. Pointer and keyboard input on it
 * goes to the server (<c>input/pointer</c>, <c>input/key</c>), which injects it into the editor; what the editor
 * changes in the document arrives as ordinary source changes. An extended editor's "expand" (Phase 16d) opens its
 * extended part here too.
 */
export class EditorDialog {
  private readonly dialog: HTMLElement;
  private readonly surface: StreamedSurface;

  private constructor(
    connection: DesignerConnection,
    readonly documentId: number,
    title: string,
    size: { width: number; height: number },
    onError: (message: string) => void,
    theme: EditorTheme,
  ) {
    this.dialog = document.createElement('div');
    this.dialog.id = 'editor-dialog';
    this.dialog.setAttribute('role', 'dialog');
    this.dialog.setAttribute('aria-label', title);
    this.dialog.tabIndex = 0;
    const header = document.createElement('header');
    const name = document.createElement('span');
    name.textContent = title;
    const close = document.createElement('button');
    close.type = 'button';
    close.id = 'editor-close';
    close.textContent = 'Close';
    close.addEventListener('click', () => void this.close());
    header.append(name, close);
    this.surface = new StreamedSurface(connection, documentId, size, this.dialog, onError, () => void this.close(), '--chrome-background', theme);
    this.surface.canvas.id = 'editor-frame';
    this.surface.onServerClose = () => void this.close();
    this.dialog.append(header, this.surface.canvas);
    document.body.append(this.dialog);
  }

  /** Opens a property's editor (with extended, an extended editor's extended part); resolves when its surface is shown. */
  static async open(
    connection: DesignerConnection,
    ownerId: number,
    componentId: string,
    name: string,
    onError: (message: string) => void,
    extended = false,
    owner?: string,
  ): Promise<EditorDialog> {
    const theme = editorColors('--chrome-background');
    const opened = await connection.request('property/openEditor', { documentId: ownerId, componentIds: [componentId], name, extended: extended || undefined, theme });
    const dialog = new EditorDialog(connection, opened.editorDocumentId, owner ? `${name} — ${owner}` : name, opened.size, onError, theme);
    await dialog.surface.start(opened.size);
    dialog.dialog.focus();
    return dialog;
  }

  async close(): Promise<void> {
    this.dialog.remove();
    await this.surface.close();
  }
}
