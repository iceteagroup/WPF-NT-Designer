// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { View } from './view';

/** Scroll bar thickness, CSS pixels. */
export const SCROLLBAR = 12;

/** Room scrolled past the root on each side, in CSS pixels at any zoom. */
export const SCROLL_MARGIN = 32;

/** One scroll bar's state: hidden when everything fits, else the scrollable range and the thumb as fractions. */
export interface ScrollGeometry {
  visible: boolean;
  /** The design-unit range the bar covers. */
  min: number;
  max: number;
  /** The thumb's start and length as fractions of the track (0..1). */
  thumbStart: number;
  thumbLength: number;
}

/**
 * One axis of the surface's scroll bars: the range is the root (0..rootLength) with a margin on both sides, widened
 * to include what the view shows now (a zoom at the cursor can scroll past it), so the thumb never jumps.
 * @param scroll The design unit at the viewport's start.
 * @param viewport The viewport's length in design units.
 * @param root The root's length in design units.
 * @param margin The margin in design units.
 */
export function scrollGeometry(scroll: number, viewport: number, root: number, margin: number): ScrollGeometry {
  const min = Math.min(-margin, scroll);
  const max = Math.max(root + margin, scroll + viewport);
  const range = max - min;
  // Shown while part of the root is out of view; the margins only give room to scroll past its edges.
  const visible = range - viewport > 0.5 && (scroll > 0.5 || scroll + viewport < root - 0.5);
  return {
    visible,
    min,
    max,
    thumbStart: visible ? (scroll - min) / range : 0,
    thumbLength: visible ? Math.min(1, viewport / range) : 1,
  };
}

/**
 * Scroll bars over the surface's right and bottom edges: dragging a thumb scrolls,
 * clicking the track pages. The wheel and the keyboard keep working as before; the bars follow the view.
 */
export class ScrollBars {
  private readonly bars: { horizontal: HTMLElement; vertical: HTMLElement };

  constructor(
    private readonly surface: HTMLElement,
    private readonly view: View,
    private readonly rootSize: () => { width: number; height: number },
  ) {
    this.bars = { horizontal: this.create('horizontal'), vertical: this.create('vertical') };
    view.onChange(() => this.update());
    new ResizeObserver(() => this.update()).observe(surface);
    this.update();
  }

  /** Redraws the bars (after the root's size changed). */
  update(): void {
    for (const horizontal of [true, false]) {
      const bar = horizontal ? this.bars.horizontal : this.bars.vertical;
      const g = this.geometry(horizontal);
      bar.hidden = !g.visible;
      const thumb = bar.firstElementChild as HTMLElement;
      const track = this.trackLength(horizontal);
      const length = Math.max(16, g.thumbLength * track);
      const start = g.thumbStart * (track - length) / Math.max(1e-9, 1 - g.thumbLength);
      thumb.style[horizontal ? 'left' : 'top'] = `${g.thumbLength >= 1 ? 0 : start}px`;
      thumb.style[horizontal ? 'width' : 'height'] = `${length}px`;
      bar.setAttribute('aria-valuemin', String(Math.round(g.min)));
      bar.setAttribute('aria-valuemax', String(Math.round(g.max)));
      bar.setAttribute('aria-valuenow', String(Math.round(horizontal ? this.view.scrollX : this.view.scrollY)));
    }
  }

  private geometry(horizontal: boolean): ScrollGeometry {
    const zoom = this.view.zoom;
    const root = this.rootSize();
    const viewport = (horizontal ? this.surface.clientWidth : this.surface.clientHeight) / zoom;
    return scrollGeometry(horizontal ? this.view.scrollX : this.view.scrollY, viewport, horizontal ? root.width : root.height, SCROLL_MARGIN / zoom);
  }

  private trackLength(horizontal: boolean): number {
    // The bars stop short of each other at the corner.
    return Math.max(1, (horizontal ? this.surface.clientWidth : this.surface.clientHeight) - SCROLLBAR);
  }

  private create(orientation: 'horizontal' | 'vertical'): HTMLElement {
    const horizontal = orientation === 'horizontal';
    const bar = document.createElement('div');
    bar.className = `scrollbar scrollbar-${orientation}`;
    bar.setAttribute('role', 'scrollbar');
    bar.setAttribute('aria-orientation', orientation);
    bar.setAttribute('aria-label', horizontal ? 'Scroll horizontally' : 'Scroll vertically');
    const thumb = document.createElement('div');
    thumb.className = 'scrollbar-thumb';
    bar.append(thumb);
    this.surface.append(bar);

    // Clicking the track pages towards the click; dragging the thumb scrolls with it.
    bar.addEventListener('pointerdown', e => {
      e.preventDefault();
      e.stopPropagation();
      const g = this.geometry(horizontal);
      const track = this.trackLength(horizontal);
      const page = (horizontal ? this.surface.clientWidth : this.surface.clientHeight) * 0.9;
      if (e.target !== thumb) {
        const r = thumb.getBoundingClientRect();
        const before = horizontal ? e.clientX < r.left : e.clientY < r.top;
        if (horizontal) this.view.scrollBy(before ? -page : page, 0);
        else this.view.scrollBy(0, before ? -page : page);
        return;
      }

      thumb.setPointerCapture(e.pointerId);
      const from = horizontal ? e.clientX : e.clientY;
      const scrollFrom = horizontal ? this.view.scrollX : this.view.scrollY;
      const thumbLength = Math.max(16, g.thumbLength * track);
      const unitsPerPixel = (g.max - g.min) * (1 - g.thumbLength) / Math.max(1, track - thumbLength);
      const move = (ev: PointerEvent): void => {
        const to = scrollFrom + ((horizontal ? ev.clientX : ev.clientY) - from) * unitsPerPixel;
        const clamped = Math.min(g.max - (g.max - g.min) * g.thumbLength, Math.max(g.min, to));
        if (horizontal) this.view.set(this.view.zoom, clamped, this.view.scrollY);
        else this.view.set(this.view.zoom, this.view.scrollX, clamped);
      };
      const up = (): void => {
        thumb.removeEventListener('pointermove', move);
        thumb.removeEventListener('pointerup', up);
        thumb.removeEventListener('pointercancel', up);
      };
      thumb.addEventListener('pointermove', move);
      thumb.addEventListener('pointerup', up);
      thumb.addEventListener('pointercancel', up);
    });
    return bar;
  }
}
