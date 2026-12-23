// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { Frame } from '../../protocol-ts/src/frames';
import type { EditorTheme, Requests, ThemeKind } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';
import { route } from './frameroutes';
import { SurfaceView } from './surface';
import { computedTokenColor, editorTheme } from './theme';

/**
 * An editor surface streamed from the server (a property editor, a category editor or an extended editor): its frames
 * are painted on a canvas, and pointer and keyboard input on it goes to the server (<c>input/pointer</c>,
 * <c>input/key</c>), which injects it into the editor; what the editor changes in the document arrives as ordinary
 * source changes. The editor dialog and the property grid's inline editors (Phase 16d) are built on it.
 */
// The open streamed surfaces by document id, and the connections whose `editor/surfaceReset` is routed to them.
const surfaces = new Map<number, StreamedSurface>();
const resetRouted = new WeakSet<DesignerConnection>();

// The designer's theme (set by the page; light until then).
let currentTheme: () => ThemeKind = () => 'light';

/**
 * The colours an editor surface shown on a background token is drawn with: the designer's theme now. Editors are
 * opened with them (`theme` of `property/openEditor` and `property/openCategoryEditor`).
 */
export function editorColors(background: string): EditorTheme {
  return editorTheme(currentTheme(), background, computedTokenColor);
}

/** Names the designer's theme for editor surfaces (the page's theme manager, its effective theme). */
export function setEditorThemeSource(theme: () => ThemeKind): void {
  currentTheme = theme;
}

/** The designer's theme changed: every open editor surface is drawn again in its colours (`editor/setTheme`). */
export function rethemeEditorSurfaces(): void {
  for (const surface of surfaces.values()) surface.retheme();
}

export class StreamedSurface {
  readonly canvas: HTMLCanvasElement;
  private readonly view: SurfaceView;
  private closed = false;
  private applied: EditorTheme;

  constructor(
    private readonly connection: DesignerConnection,
    readonly documentId: number,
    size: { width: number; height: number },
    /** The element that takes the keyboard focus for the surface (the dialog, or the inline editor's box). */
    private readonly focusTarget: HTMLElement,
    private readonly onError: (message: string) => void,
    /** Escape, when set (the dialog closes on it); otherwise Escape goes to the editor. */
    onEscape?: () => void,
    /** The token of the background the surface is shown on (its colours follow the theme, `editorColors`). */
    private readonly background = '--chrome-background',
    /** The colours the editor was opened with (`theme` of its opening request); light when none were sent. */
    opened?: EditorTheme,
  ) {
    this.canvas = document.createElement('canvas');
    this.size(size);
    this.view = new SurfaceView(this.canvas);
    // The colours the server draws it in (tests read their kind as data-theme; `retheme` changes them).
    this.applied = opened ?? { kind: 'light' };
    this.canvas.dataset.theme = this.applied.kind;
    const pointer = (kind: 'down' | 'move' | 'up') => (e: PointerEvent): void => {
      // A move goes to the editor while a button is down: a drag (a slider's thumb, P2), not every hover.
      if (kind === 'move' && (e.buttons & 1) === 0) return;
      const r = this.canvas.getBoundingClientRect();
      // Shown narrower than drawn in a narrow panel (X3): the pointer in the editor's own units.
      const scale = r.width > 0 ? this.width / r.width : 1;
      const params: Requests['input/pointer']['params'] = {
        documentId,
        kind,
        position: { x: (e.clientX - r.left) * scale, y: (e.clientY - r.top) * scale },
        buttons: e.buttons,
        modifiers: { shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey },
        clickCount: e.detail || 1,
      };
      if (kind === 'down') {
        // The drag keeps going to the editor outside its canvas.
        try {
          this.canvas.setPointerCapture(e.pointerId);
        } catch {
          // a pointer that is not active (a synthetic event)
        }
      }

      this.queuePointer(params);
      if (kind === 'down') focusTarget.focus();
    };
    this.canvas.addEventListener('pointerdown', pointer('down'));
    this.canvas.addEventListener('pointermove', pointer('move'));
    this.canvas.addEventListener('pointerup', pointer('up'));
    focusTarget.addEventListener('keydown', e => {
      if (e.key === 'Escape' && onEscape) {
        onEscape();
        return;
      }

      if (['Shift', 'Control', 'Alt', 'Meta'].includes(e.key)) return;
      // Save (Ctrl+S, Cmd+S) is the page's and the IDE's, as everywhere else in the designer: it goes on to them.
      if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key.toLowerCase() === 's') return;
      // The key is the editor's: not the page's shortcuts, not the grid's.
      e.preventDefault();
      e.stopPropagation();
      const key = {
        documentId,
        kind: 'down' as const,
        key: e.key,
        code: e.code,
        modifiers: { shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey },
      };
      // After the pointer's input before it (the click that put the caret in a text box).
      this.inputChain = this.inputChain.then(() => this.send('input/key', key));
    });
    route(documentId, frame => this.paint(frame));
    surfaces.set(documentId, this);
    // The theme may have changed while the editor was opening (it was not among the surfaces then): catch up.
    this.retheme();
    if (!resetRouted.has(connection)) {
      resetRouted.add(connection);
      // After a restart of the surface host (a rebuild, Reload designer, Disable project code; Phase 16h) the server
      // opened the editor again under the same id: redraw it at its size.
      connection.onNotification('editor/surfaceReset', p => void surfaces.get(p.documentId)?.reset(p.size));
      // The editor's element is gone after a restart: the server closed the surface.
      connection.onNotification('editor/surfaceClosed', p => surfaces.get(p.documentId)?.closedByServer(p.message));
    }
  }

  /**
   * Called when the server closed the surface (its element is gone, Phase 16h): the dialog closes itself, an inline
   * editor is opened again for the element as it is now. Without it the server's message is reported; with it the
   * closing is what the user sees, and no error stays in the status line (after Order or Group Into).
   */
  onServerClose: (() => void) | undefined;

  private closedByServer(message: string): void {
    if (this.closed) return;
    this.closed = true;
    route(this.documentId, undefined);
    surfaces.delete(this.documentId);
    this.view.dispose();
    this.resized?.disconnect();
    this.canvas.dataset.closed = 'true';
    if (this.onServerClose) this.onServerClose();
    else this.onError(message);
  }

  /** Redraws the surface after the server opened its editor again (Phase 16h): its size and a new viewport. */
  async reset(size: { width: number; height: number }): Promise<void> {
    if (this.closed) return;
    this.size(size);
    this.canvas.dataset.resets = String(Number(this.canvas.dataset.resets ?? '0') + 1);
    try {
      await this.start(size);
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }
  }

  /** Draws the editor again in the designer's theme now, when its colours differ from those it has; its state stays. */
  retheme(): void {
    if (this.closed) return;
    const theme = editorColors(this.background);
    if (sameTheme(theme, this.applied)) return;
    this.applied = theme;
    void this.connection.request('editor/setTheme', { documentId: this.documentId, theme }).then(() => {
      if (this.applied === theme) this.canvas.dataset.theme = theme.kind;
    }, () => {
      // Closed meanwhile.
    });
  }

  // The editor's width in its own units, for the pointer.
  private width = 1;

  // The canvas at the editor's size, scaled down with its aspect ratio kept when its column is narrower (X3: the
  // Layout block's 256 units cut off the Stretch button and the Margin box in a narrow property column).
  private size(size: { width: number; height: number }): void {
    this.width = size.width;
    this.canvas.style.width = `${size.width}px`;
    this.canvas.style.maxWidth = '100%';
    this.canvas.style.height = `${size.height}px`;
    this.fit = (): void => {
      const shown = this.canvas.clientWidth;
      const height = `${shown > 0 && shown < size.width ? (size.height * shown) / size.width : size.height}px`;
      if (this.canvas.style.height !== height) this.canvas.style.height = height;
    };
    this.resized?.disconnect();
    this.resized = typeof ResizeObserver === 'undefined' ? undefined : new ResizeObserver(() => this.fit());
    this.resized?.observe(this.canvas);
    if (this.canvas.parentElement) this.resized?.observe(this.canvas.parentElement);
  }

  private resized: ResizeObserver | undefined;
  // Sets the canvas's height for the width it is shown at; also after every frame (a full frame sizes the canvas).
  private fit: () => void = () => undefined;

  /** Asks the server for the surface's frames at its size. */
  async start(size: { width: number; height: number }): Promise<void> {
    await this.connection.request('viewport/set', {
      documentId: this.documentId,
      zoom: 1,
      dpr: window.devicePixelRatio,
      scrollX: 0,
      scrollY: 0,
      width: Math.ceil(size.width),
      height: Math.ceil(size.height),
    });
  }

  private paint(frame: Frame): void {
    if (this.closed) return;
    const seq = frame.header.frameSeq;
    this.view.paint(frame, window.devicePixelRatio, () => {
      // A full frame sets the canvas's size to the frame's again: its height follows the width it is shown at.
      this.fit();
      this.canvas.dataset.frames = String(Number(this.canvas.dataset.frames ?? '0') + 1);
      this.connection.notify('frame/ack', { documentId: this.documentId, seq });
    });
  }

  // The input in order, one request at a time; the pointer's moves that arrive while one is on its way become one (the
  // last), so a drag does not queue a request for every pointer event.
  private inputChain: Promise<void> = Promise.resolve();
  private pendingMove?: Requests['input/pointer']['params'];

  private queuePointer(params: Requests['input/pointer']['params']): void {
    if (params.kind === 'move') {
      const queued = this.pendingMove !== undefined;
      this.pendingMove = params;
      if (queued) return;
      this.inputChain = this.inputChain.then(() => {
        const move = this.pendingMove;
        this.pendingMove = undefined;
        return move ? this.send('input/pointer', move) : undefined;
      });
      return;
    }

    this.inputChain = this.inputChain.then(() => this.send('input/pointer', params));
  }

  /**
   * Sends the wheel over the surface to the editor, for a surface shown in a dialog; an inline editor leaves the wheel
   * to the property panel, which scrolls.
   */
  takeWheel(): void {
    // WPF scrolls three lines for every wheel event, whatever its size: one event for every 50 pixels (about three
    // lines), so a mouse's notch and a touchpad's many small steps both scroll as far as they do elsewhere.
    const step = 50;
    let turned = 0;
    this.canvas.addEventListener('wheel', e => {
      if (e.ctrlKey || e.metaKey || e.deltaY === 0) return;
      const delta = e.deltaMode === WheelEvent.DOM_DELTA_LINE ? e.deltaY * 16 : e.deltaMode === WheelEvent.DOM_DELTA_PAGE ? e.deltaY * this.canvas.clientHeight : e.deltaY;
      turned = Math.sign(turned) === -Math.sign(delta) ? delta : turned + delta;
      const r = this.canvas.getBoundingClientRect();
      const scale = r.width > 0 ? this.width / r.width : 1;
      for (; Math.abs(turned) >= step; turned -= Math.sign(turned) * step) {
        this.queuePointer({
          documentId: this.documentId,
          kind: 'wheel',
          position: { x: (e.clientX - r.left) * scale, y: (e.clientY - r.top) * scale },
          buttons: e.buttons,
          modifiers: { shift: e.shiftKey, ctrl: false, alt: e.altKey, meta: false },
          clickCount: 0,
          deltaY: Math.sign(turned) * 100,
        });
      }
    }, { passive: true });
  }

  private async send<M extends 'input/pointer' | 'input/key'>(method: M, params: Requests[M]['params']): Promise<void> {
    try {
      await this.connection.request(method, params);
    } catch (e) {
      this.onError(e instanceof Error ? e.message : String(e));
    }
  }

  /** Stops the frames and closes the editor's document on the server. */
  async close(): Promise<void> {
    if (this.closed) return;
    this.closed = true;
    route(this.documentId, undefined);
    surfaces.delete(this.documentId);
    this.view.dispose();
    this.resized?.disconnect();
    try {
      await this.connection.request('document/close', { documentId: this.documentId });
    } catch {
      // Already closed.
    }
  }
}

function sameTheme(a: EditorTheme, b: EditorTheme): boolean {
  const keys = new Set([...Object.keys(a), ...Object.keys(b)]) as Set<keyof EditorTheme>;
  return [...keys].every(k => a[k] === b[k]);
}
