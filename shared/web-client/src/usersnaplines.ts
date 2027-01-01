// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { UserSnapLine } from '../../protocol-ts/src/protocol';
import type { DesignerConnection } from './connection';
import type { Rulers } from './rulers';
import type { View } from './view';

/** How near a ruler's marker a press must be to take it, in screen pixels. */
export const MARKER_PIXELS = 5;

/** How far the pointer moves before a press on a marker is a drag, in screen pixels. */
const DRAG_PIXELS = 3;

/** How near a line on the design surface a press must be to take it, in screen pixels. */
const LINE_PIXELS = 3;

const HINT = 'Click: add a snap line. Click its marker: remove it. Drag the line or its marker: move it with the controls on it.';

/** The line of an orientation nearest to a position, within a distance in screen pixels (by default a marker's). */
export function lineAt(lines: readonly UserSnapLine[], orientation: UserSnapLine['orientation'], position: number, zoom: number, pixels = MARKER_PIXELS): UserSnapLine | undefined {
  let found: UserSnapLine | undefined;
  for (const line of lines) {
    if (line.orientation !== orientation || Math.abs(line.position - position) * zoom > pixels) continue;
    if (!found || Math.abs(line.position - position) < Math.abs(found.position - position)) found = line;
  }

  return found;
}

/**
 * The user's own snap lines: placed and removed on the rulers, moved there or on the surface, kept in the document
 * (`d:SnapLines` on the root). The top ruler holds the vertical lines, the left one the horizontal lines. The server
 * sends them with every drag package, so drags snap to them as to the other lines.
 */
export class UserSnapLines {
  private lines: UserSnapLine[] = [];
  private moving: { line: UserSnapLine; to: number } | undefined;
  private pressed = false;
  // The requests in flight: what the server lists before the last of them is done is already out of date.
  private pending = 0;

  constructor(
    private readonly connection: DesignerConnection,
    private readonly documentId: number,
    private readonly rulers: Rulers,
    private readonly view: View,
    private readonly draw: (lines: readonly UserSnapLine[]) => void,
    private readonly fail: (e: unknown) => void,
  ) {
    this.attach(rulers.top, 'vertical');
    this.attach(rulers.left, 'horizontal');
    void this.refresh();
  }

  /** Reads the lines again: after every change of the source (an undo, the XAML typed by hand). */
  async refresh(): Promise<void> {
    try {
      const { lines } = await this.connection.request('snapLines/list', { documentId: this.documentId });
      if (this.pending > 0) return;
      this.lines = lines;
      this.show();
    } catch (e) {
      this.fail(e);
    }
  }

  private show(): void {
    const moving = this.moving;
    const shown = moving ? this.lines.map(l => (l.orientation === moving.line.orientation && l.position === moving.line.position ? { ...l, position: moving.to } : l)) : this.lines;
    this.rulers.setLines(shown);
    this.draw(shown);
  }

  /** Whether a press on a line or a ruler is in progress. */
  get busy(): boolean {
    return this.pressed;
  }

  /** The line under a point of the surface (design units): of two that cross there, the nearer. */
  at(point: { x: number; y: number }): UserSnapLine | undefined {
    const x = lineAt(this.lines, 'vertical', point.x, this.view.zoom, LINE_PIXELS);
    const y = lineAt(this.lines, 'horizontal', point.y, this.view.zoom, LINE_PIXELS);
    return x && y ? (Math.abs(x.position - point.x) <= Math.abs(y.position - point.y) ? x : y) : x ?? y;
  }

  private attach(ruler: HTMLCanvasElement, orientation: UserSnapLine['orientation']): void {
    ruler.title = HINT;
    ruler.addEventListener('pointerdown', down => {
      if (down.button !== 0 || this.pressed) return;
      down.preventDefault();
      const box = ruler.getBoundingClientRect();
      const position = orientation === 'vertical' ? (down.clientX - box.left) / this.view.zoom + this.view.scrollX : (down.clientY - box.top) / this.view.zoom + this.view.scrollY;
      const hit = lineAt(this.lines, orientation, position, this.view.zoom);
      this.press(down, ruler, hit, () => {
        const lines = hit ? this.lines.filter(l => l !== hit) : [...this.lines, { orientation, position: Math.round(position) + 0 }];
        void this.change(lines, () => this.connection.request('snapLines/set', { documentId: this.documentId, lines }));
      });
    });
  }

  /** Follows a press until its release: a drag moves the line (Escape puts it back), a release in place is a click. */
  press(down: PointerEvent, target: HTMLElement, line: UserSnapLine | undefined, click: () => void): void {
    this.pressed = true;
    target.setPointerCapture(down.pointerId);
    const along = (e: PointerEvent): number => (line?.orientation === 'vertical' ? e.clientX / this.view.zoom + this.view.scrollX : e.clientY / this.view.zoom + this.view.scrollY);
    const start = along(down);
    const move = (e: PointerEvent): void => {
      if (!line || (!this.moving && Math.abs(along(e) - start) * this.view.zoom < DRAG_PIXELS)) return;
      // The line keeps its distance from the pointer.
      this.moving = { line, to: Math.round(line.position + along(e) - start) + 0 };
      this.show();
    };
    const stop = (): void => {
      this.pressed = false;
      target.removeEventListener('pointermove', move);
      target.removeEventListener('pointerup', up);
      target.removeEventListener('pointercancel', cancel);
      window.removeEventListener('keydown', key, true);
    };
    const cancel = (): void => {
      stop();
      this.moving = undefined;
      this.show();
    };
    const key = (e: KeyboardEvent): void => {
      if (e.key !== 'Escape') return;
      e.preventDefault();
      e.stopPropagation();
      cancel();
    };
    const up = (e: PointerEvent): void => {
      move(e);
      stop();
      const moving = this.moving;
      this.moving = undefined;
      if (!moving) {
        click();
      } else if (moving.to === moving.line.position) {
        this.show();
      } else {
        const same = (l: UserSnapLine): boolean => l.orientation === moving.line.orientation && l.position === moving.line.position;
        void this.change(this.lines.map(l => (same(l) ? { ...l, position: moving.to } : l)), () => this.connection.request('snapLines/move', { documentId: this.documentId, line: moving.line, to: moving.to }));
      }
    };
    target.addEventListener('pointermove', move);
    target.addEventListener('pointerup', up);
    target.addEventListener('pointercancel', cancel);
    window.addEventListener('keydown', key, true);
  }

  // Shows the change at once (the next click builds on it), then what the server made of it.
  private async change(lines: UserSnapLine[], request: () => Promise<unknown>): Promise<void> {
    this.lines = lines;
    this.show();
    this.pending++;
    try {
      await request();
    } catch (e) {
      this.fail(e);
    } finally {
      this.pending--;
    }

    await this.refresh();
  }
}
