// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { CategoryEditorInfo, EditorTheme } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';
import { editorColors, StreamedSurface } from './streamedsurface';

// What the editors are shown on (styles.css): a category block on the property grid, an extended editor in its framed
// drop-down; their surfaces take that background (Phase 16d blocks follow the designer's theme).
const CATEGORY_BACKGROUND = '--chrome-background';
const EXTENDED_BACKGROUND = '--control-background';

/** What the header of an extended editor's drop-down does (Phase 16d). */
export interface ExtendedEditorActions {
  pinned: boolean;
  pin(pinned: boolean): void;
  expand(): void;
  close(): void;
}

interface Entry {
  element: HTMLElement;
  surface?: StreamedSurface;
  closed: boolean;
}

/**
 * The streamed editors the property grid shows inline (Phase 16d): a category's editor above its properties, and an
 * extended editor's drop-down below its row. Each is opened once and kept while the grid redraws (the same element is
 * put back, so its frames and focus survive); a redraw that no longer shows one closes it on the server. A redraw is
 * framed by <see cref="begin"/> and <see cref="end"/>.
 */
export class InlineEditors {
  private readonly entries = new Map<string, Entry>();
  private readonly shown = new Set<string>();

  constructor(
    private readonly connection: DesignerConnection,
    private readonly documentId: number,
    private readonly onError: (message: string) => void,
  ) {}

  /** Starts a redraw: what it does not show again is closed by <see cref="end"/>. */
  begin(): void {
    this.shown.clear();
  }

  /** Ends a redraw: the editors it did not show are closed. */
  end(): void {
    for (const [key, entry] of [...this.entries]) {
      if (this.shown.has(key)) continue;
      this.entries.delete(key);
      this.closeEntry(entry);
    }
  }

  /** Closes every editor (the grid is gone). */
  closeAll(): void {
    this.begin();
    this.end();
  }

  /** The block of a category's editor for one component, shown above the category's properties. */
  category(componentId: string, category: string, editor: CategoryEditorInfo): HTMLElement {
    const key = `category:${componentId}:${editor.id}`;
    return this.entry(key, () => {
      const element = document.createElement('div');
      element.className = 'prop-category-editor';
      element.dataset.category = category;
      element.dataset.editorId = editor.id;
      element.setAttribute('role', 'group');
      element.setAttribute('aria-label', `${editor.title} editor`);
      return element;
    }, theme => this.connection.request('property/openCategoryEditor', { documentId: this.documentId, componentId, editorId: editor.id, theme }), `prop-category-surface-${category}`, undefined, CATEGORY_BACKGROUND);
  }

  /** The drop-down of a property's extended editor, shown below its row, with pin, expand and close. */
  extended(componentId: string, name: string, actions: ExtendedEditorActions): HTMLElement {
    const key = `extended:${componentId}:${name}`;
    const element = this.entry(key, () => {
      const panel = document.createElement('div');
      panel.className = 'prop-extended-editor';
      panel.dataset.name = name;
      panel.setAttribute('role', 'group');
      panel.setAttribute('aria-label', `${name} editor`);
      const header = document.createElement('div');
      header.className = 'prop-extended-header';
      const title = document.createElement('span');
      title.textContent = name;
      const button = (className: string, text: string, label: string, click: () => void): HTMLButtonElement => {
        const b = document.createElement('button');
        b.type = 'button';
        b.className = className;
        b.textContent = text;
        b.title = label;
        b.setAttribute('aria-label', label);
        b.addEventListener('click', click);
        return b;
      };
      const pin = button('prop-extended-pin', '📌', 'Pin', () => this.pinAction(panel)?.pin(pin.getAttribute('aria-pressed') !== 'true'));
      header.append(
        title,
        pin,
        button('prop-extended-expand', '⤢', 'Expand', () => this.pinAction(panel)?.expand()),
        button('prop-extended-close', '×', 'Close', () => this.pinAction(panel)?.close()),
      );
      panel.append(header);
      return panel;
    }, theme => this.connection.request('property/openEditor', { documentId: this.documentId, componentIds: [componentId], name, extended: true, theme }),
    `prop-extended-surface-${name.replace(/\W/g, '-')}`, () => this.pinAction(element)?.close(), EXTENDED_BACKGROUND);
    actionsOf.set(element, actions);
    element.dataset.pinned = String(actions.pinned);
    element.querySelector('.prop-extended-pin')?.setAttribute('aria-pressed', String(actions.pinned));
    return element;
  }

  private pinAction(element: HTMLElement): ExtendedEditorActions | undefined {
    return actionsOf.get(element);
  }

  // The element of an editor: the one shown before, or a new one whose surface opens now.
  private entry(key: string, create: () => HTMLElement, open: (theme: EditorTheme) => Promise<{ editorDocumentId: number; size: { width: number; height: number } }>, boxId: string, onEscape: (() => void) | undefined, background: string): HTMLElement {
    this.shown.add(key);
    const existing = this.entries.get(key);
    if (existing) return existing.element;
    const element = create();
    const box = document.createElement('div');
    box.className = 'prop-surface';
    box.id = boxId;
    box.tabIndex = 0;
    element.append(box);
    const entry: Entry = { element, closed: false };
    this.entries.set(key, entry);
    void (async () => {
      try {
        // The colours the editor opens with; the surface catches up when the theme changes before it is shown.
        const theme = editorColors(background);
        const opened = await open(theme);
        const surface = new StreamedSurface(this.connection, opened.editorDocumentId, opened.size, box, this.onError, onEscape, background, theme);
        surface.canvas.className = 'prop-surface-frame';
        if (entry.closed) {
          await surface.close();
          return;
        }

        entry.surface = surface;
        // The element moved (Order, Group Into) or went away: this entry goes, and the panel's next refresh opens the
        // editor of the element as it is now.
        surface.onServerClose = () => {
          if (this.entries.get(key) === entry) this.entries.delete(key);
          this.closeEntry(entry);
        };
        box.append(surface.canvas);
        await surface.start(opened.size);
      } catch (e) {
        box.textContent = e instanceof Error ? e.message : String(e);
        box.dataset.error = 'true';
      }
    })();
    return element;
  }

  private closeEntry(entry: Entry): void {
    entry.closed = true;
    entry.element.remove();
    void entry.surface?.close();
  }
}

const actionsOf = new WeakMap<HTMLElement, ExtendedEditorActions>();
