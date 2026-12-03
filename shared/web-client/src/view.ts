// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

/** Zoom limits; the server enforces the same. */
export const MIN_ZOOM = 0.25;
export const MAX_ZOOM = 8;

/** Zoom presets of the toolbar's viewport selector and of Ctrl+wheel steps. */
export const ZOOM_STEPS = [0.25, 0.33, 0.5, 0.67, 0.75, 1, 1.25, 1.5, 2, 3, 4, 6, 8] as const;

export interface Point {
  x: number;
  y: number;
}

/**
 * The view of the design surface: zoom and the design-unit point at the viewport's top-left corner. Layout stays in
 * design units at 100%; zoom is only a transform, so it can never move a control.
 */
export class View {
  private readonly listeners: (() => void)[] = [];

  constructor(public zoom = 1, public scrollX = 0, public scrollY = 0) {}

  /** Design units to viewport CSS pixels. */
  toScreen(x: number, y: number): Point {
    return { x: (x - this.scrollX) * this.zoom, y: (y - this.scrollY) * this.zoom };
  }

  /** Viewport CSS pixels to design units. */
  toDesign(x: number, y: number): Point {
    return { x: x / this.zoom + this.scrollX, y: y / this.zoom + this.scrollY };
  }

  /** Sets zoom and scroll; listeners hear about real changes only. */
  set(zoom: number, scrollX = this.scrollX, scrollY = this.scrollY): void {
    const z = clampZoom(zoom);
    if (z === this.zoom && scrollX === this.scrollX && scrollY === this.scrollY) return;
    this.zoom = z;
    this.scrollX = scrollX;
    this.scrollY = scrollY;
    for (const l of this.listeners) l();
  }

  /** Zooms keeping the design point under a viewport point where it is (Ctrl+wheel at the cursor). */
  zoomAt(zoom: number, at: Point): void {
    const z = clampZoom(zoom);
    const anchor = this.toDesign(at.x, at.y);
    this.set(z, anchor.x - at.x / z, anchor.y - at.y / z);
  }

  /** Scrolls by viewport CSS pixels. */
  scrollBy(dx: number, dy: number): void {
    this.set(this.zoom, this.scrollX + dx / this.zoom, this.scrollY + dy / this.zoom);
  }

  /** Calls the listener after every change; returns a function that stops it. */
  onChange(listener: () => void): () => void {
    this.listeners.push(listener);
    return () => {
      const at = this.listeners.indexOf(listener);
      if (at >= 0) this.listeners.splice(at, 1);
    };
  }
}

export function clampZoom(zoom: number): number {
  return Math.min(MAX_ZOOM, Math.max(MIN_ZOOM, Math.round(zoom * 1000) / 1000));
}

/** The next zoom step up (direction 1) or down (-1) from a zoom. */
export function stepZoom(zoom: number, direction: 1 | -1): number {
  if (direction > 0) return ZOOM_STEPS.find(z => z > zoom + 1e-9) ?? MAX_ZOOM;
  return [...ZOOM_STEPS].reverse().find(z => z < zoom - 1e-9) ?? MIN_ZOOM;
}

/** The zoom that fits a root of a size into a viewport, with a margin, within the limits. */
export function fitZoom(root: { width: number; height: number }, viewport: { width: number; height: number }, margin = 16): number {
  if (root.width <= 0 || root.height <= 0) return 1;
  return clampZoom(Math.min((viewport.width - 2 * margin) / root.width, (viewport.height - 2 * margin) / root.height));
}

/**
 * The CSS transform that shows a frame rendered for one view in another view, until a frame for the new view arrives:
 * a frame pixel p shows design point p/fz + fs, which the new view puts at (p/fz + fs - s) * z.
 */
export function frameTransform(frame: { zoom: number; scrollX: number; scrollY: number }, view: { zoom: number; scrollX: number; scrollY: number }): string {
  const k = view.zoom / frame.zoom;
  const tx = (frame.scrollX - view.scrollX) * view.zoom;
  const ty = (frame.scrollY - view.scrollY) * view.zoom;
  return Math.abs(k - 1) < 1e-9 && Math.abs(tx) < 1e-6 && Math.abs(ty) < 1e-6 ? '' : `matrix(${k}, 0, 0, ${k}, ${tx}, ${ty})`;
}

/** The ruler step (design units between minor ticks) that keeps ticks at least a few pixels apart at a zoom. */
export function rulerStep(zoom: number, minPixels = 6): number {
  for (const step of [1, 2, 5, 10, 20, 50, 100, 200, 500, 1000]) {
    if (step * zoom >= minPixels) return step;
  }

  return 1000;
}
