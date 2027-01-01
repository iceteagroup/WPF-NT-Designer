// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

// Dragging without the browser's own drag and drop (`drags=pointer`, host.ts), for a host whose web view never gives
// the page its drags back: Avalonia's NativeWebView on Linux starts one, but its window takes the dragover and the
// drop, so a page hears of dragstart and dragend only. The designer page's toolbox, data and resources panels follow
// the pointer already; for the elements that use the browser's drag (the outline's rows) this raises the same drag
// events from the pointer. It stays within the page: a panel in a web view of its own cannot reach another one this way.

/** The drag events a pointer drag raises, in the order the browser does: the element under the pointer hears them. */
export class PointerDrag {
  private over: Element | null = null;
  private accepted = false;

  constructor(
    private readonly source: Element,
    private readonly raise: (target: Element, type: string, at: Point) => boolean,
  ) {}

  /** Starts it; false when the source refuses (it prevents dragstart). */
  start(at: Point): boolean {
    return !this.raise(this.source, 'dragstart', at);
  }

  move(target: Element | null, at: Point): void {
    if (target !== this.over) {
      const left = this.over;
      this.over = target;
      if (target) this.raise(target, 'dragenter', at);
      if (left) this.raise(left, 'dragleave', at);
    }

    this.accepted = target !== null && this.raise(target, 'dragover', at);
  }

  /** The release: a drop where the last dragover was accepted (prevented), as in the browser; else the drag ends. */
  end(at: Point, drop: boolean): void {
    if (this.over) this.raise(this.over, drop && this.accepted ? 'drop' : 'dragleave', at);
    this.raise(this.source, 'dragend', at);
  }
}

export interface Point {
  clientX: number;
  clientY: number;
  screenX: number;
  screenY: number;
}

/** Keeps the browser's drag and drop from starting in this page, and has the pointer do it. */
export function usePointerDrags(self: Window & typeof globalThis = window): void {
  self.addEventListener(
    'dragstart',
    (e) => {
      if (!e.isTrusted) return;

      // Prevented, the pointer's events go on.
      e.preventDefault();
      e.stopImmediatePropagation();
      const source = e.target instanceof self.Element ? e.target.closest('[draggable=true]') : null;
      if (source) follow(self, source, e);
    },
    true,
  );
}

function follow(self: Window & typeof globalThis, source: Element, from: Point): void {
  const data = new self.DataTransfer();
  const raise = (target: Element, type: string, at: Point) =>
    !target.dispatchEvent(new self.DragEvent(type, { bubbles: true, cancelable: type !== 'dragleave' && type !== 'dragend', composed: true, dataTransfer: data, clientX: at.clientX, clientY: at.clientY, screenX: at.screenX, screenY: at.screenY }));
  const drag = new PointerDrag(source, raise);
  if (!drag.start(from)) return;

  const root = self.document.documentElement;
  root.style.cursor = 'grabbing';
  root.style.userSelect = 'none'; // the moving pointer would select the text it passes
  root.style.setProperty('-webkit-user-select', 'none');
  self.getSelection()?.removeAllRanges();
  let last = from;
  const move = (e: PointerEvent) => {
    last = e;
    if (e.buttons === 0) {
      finish(e); // released where the page did not hear it
      return;
    }

    drag.move(self.document.elementFromPoint(e.clientX, e.clientY), e);
  };
  const finish = (e: PointerEvent | KeyboardEvent) => {
    if (e instanceof self.KeyboardEvent) {
      if (e.key !== 'Escape') return;

      e.preventDefault();
      e.stopPropagation();
    }

    self.removeEventListener('pointermove', move, true);
    self.removeEventListener('pointerup', finish, true);
    self.removeEventListener('pointercancel', finish, true);
    self.removeEventListener('keydown', finish, true);
    root.style.cursor = '';
    root.style.userSelect = '';
    root.style.removeProperty('-webkit-user-select');
    drag.end('clientX' in e ? e : last, e.type === 'pointerup');
  };
  self.addEventListener('pointermove', move, true);
  self.addEventListener('pointerup', finish, true);
  self.addEventListener('pointercancel', finish, true);
  self.addEventListener('keydown', finish, true);
}
