// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

/** A pointer event's place on the screen and in the page, and when the page saw it. */
export interface SeenPointer {
  screenX: number;
  screenY: number;
  clientX: number;
  clientY: number;
  time: number;
}

/**
 * Finds the page point of a point of the screen where a drag in another view ended (VS Code's toolbox view: VS Code
 * never gives that drag to the designer's webview). When a drag ends over a page, the page sees a pointer event at once
 * at that place, the pointer's first move over it since the drag started: the event before or after the host's
 * message that names the point (the two race) gives the page point. A drag that ended elsewhere finds none.
 */
export class ScreenPoints {
  private last: SeenPointer | undefined;
  private readonly waiting = new Set<(seen: SeenPointer) => void>();

  /**
   * @param tolerance How far (screen pixels) the event may be from the point: the pointer may have moved a little.
   * @param wait How long (ms) an event before the message still counts, and how long one after it is waited for.
   */
  constructor(target: Pick<Window, 'addEventListener'>, private readonly now: () => number = () => performance.now(), private readonly tolerance = 16, private readonly wait = 1000) {
    const seen = (e: PointerEvent): void => this.seen({ screenX: e.screenX, screenY: e.screenY, clientX: e.clientX, clientY: e.clientY, time: this.now() });
    target.addEventListener('pointerover', seen, true);
    target.addEventListener('pointermove', seen, true);
  }

  /** Records a pointer event (what the listeners do; tests call it). */
  seen(pointer: SeenPointer): void {
    this.last = pointer;
    for (const w of [...this.waiting]) w(pointer);
  }

  /** The page point of a screen point, or undefined when the page sees no pointer there in time. */
  pagePoint(screenX: number, screenY: number): Promise<{ x: number; y: number } | undefined> {
    const near = (p: SeenPointer): boolean => Math.abs(p.screenX - screenX) <= this.tolerance && Math.abs(p.screenY - screenY) <= this.tolerance;
    // The screen and page offsets of one event map the point (the same within the few pixels allowed).
    const map = (p: SeenPointer): { x: number; y: number } => ({ x: p.clientX + screenX - p.screenX, y: p.clientY + screenY - p.screenY });
    const last = this.last;
    if (last && this.now() - last.time <= this.wait && near(last)) {
      this.last = undefined;
      return Promise.resolve(map(last));
    }

    return new Promise(resolve => {
      const done = (point: { x: number; y: number } | undefined): void => {
        clearTimeout(timer);
        this.waiting.delete(check);
        resolve(point);
      };
      const check = (p: SeenPointer): void => {
        if (near(p)) {
          this.last = undefined;
          done(map(p));
        }
      };
      const timer = setTimeout(() => done(undefined), this.wait);
      this.waiting.add(check);
    });
  }
}
